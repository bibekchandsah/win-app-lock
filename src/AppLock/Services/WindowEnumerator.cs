using System.Runtime.InteropServices;
using System.IO;
using AppLock.Models;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.UI.Shell;

namespace AppLock.Services;

public enum WindowControlAction
{
    Focus,
    Maximize,
    Minimize,
    Close
}

public class WindowEnumerator
{
    private const int DWMWA_CLOAKED = 14;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const uint WM_CLOSE = 0x0010;

    /// <summary>
    /// Performs Focus, Maximize, Minimize, or Close on a top-level window handle.
    /// </summary>
    public static bool PerformWindowAction(nint handle, WindowControlAction action)
    {
        if (handle == nint.Zero) return false;

        try
        {
            var hwnd = new HWND(handle);
            switch (action)
            {
                case WindowControlAction.Focus:
                    if (PInvoke.IsIconic(hwnd))
                    {
                        PInvoke.ShowWindow(hwnd, SHOW_WINDOW_CMD.SW_RESTORE);
                    }
                    else if (!PInvoke.IsWindowVisible(hwnd))
                    {
                        PInvoke.ShowWindow(hwnd, SHOW_WINDOW_CMD.SW_SHOW);
                    }
                    PInvoke.SetForegroundWindow(hwnd);
                    return true;

                case WindowControlAction.Maximize:
                    PInvoke.ShowWindow(hwnd, SHOW_WINDOW_CMD.SW_MAXIMIZE);
                    PInvoke.SetForegroundWindow(hwnd);
                    return true;

                case WindowControlAction.Minimize:
                    PInvoke.ShowWindow(hwnd, SHOW_WINDOW_CMD.SW_MINIMIZE);
                    return true;

                case WindowControlAction.Close:
                    PInvoke.PostMessage(hwnd, WM_CLOSE, default, default);
                    return true;

                default:
                    return false;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[WindowEnumerator] Action {action} failed: {ex.Message}");
            return false;
        }
    }

    public List<RunningWindow> EnumerateWindows(bool includeSelf = false, bool loadIcons = true)
    {
        var windows = new List<RunningWindow>();
        var currentProcessId = PInvoke.GetCurrentProcessId();
        var uwpResolver = ServiceContainer.UwpWindowResolver;

        unsafe
        {
            PInvoke.EnumWindows((hwnd, lParam) =>
            {
                try
                {
                    // Skip if not visible
                    if (!PInvoke.IsWindowVisible(hwnd))
                        return true;

                    // Get window title
                    int titleLength = PInvoke.GetWindowTextLength(hwnd);
                    if (titleLength == 0)
                        return true;

                    var titleBuffer = new char[titleLength + 1];
                    fixed (char* pTitle = titleBuffer)
                    {
                        PInvoke.GetWindowText(hwnd, new PWSTR(pTitle), titleBuffer.Length);
                    }
                    string title = new string(titleBuffer).TrimEnd('\0');

                    if (string.IsNullOrWhiteSpace(title))
                        return true;

                    // Skip popup and shell window titles
                    if (title.Equals("PopupHost", StringComparison.OrdinalIgnoreCase) ||
                        title.StartsWith("PopupHost", StringComparison.OrdinalIgnoreCase) ||
                        title.Equals("Taskbar", StringComparison.OrdinalIgnoreCase) ||
                        title.Equals("Program Manager", StringComparison.OrdinalIgnoreCase) ||
                        title.Equals("Windows Shell Experience Host", StringComparison.OrdinalIgnoreCase) ||
                        title.Equals("Desktop Window", StringComparison.OrdinalIgnoreCase))
                        return true;

                    // Check if cloaked (hidden by Windows, like UWP suspended apps)
                    int cloaked = 0;
                    var hr = PInvoke.DwmGetWindowAttribute(
                        hwnd,
                        (DWMWINDOWATTRIBUTE)DWMWA_CLOAKED,
                        &cloaked,
                        sizeof(int));

                    if (hr.Succeeded && cloaked != 0)
                        return true;

                    // Skip tool windows
                    int exStyle = (int)PInvoke.GetWindowLong(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
                    if ((exStyle & WS_EX_TOOLWINDOW) != 0)
                        return true;

                    // Get process info
                    uint processId = 0;
                    PInvoke.GetWindowThreadProcessId(hwnd, &processId);

                    // Skip our own process unless requested (e.g. command bar @maximize applock)
                    if (!includeSelf && processId == currentProcessId)
                        return true;

                    var hProcess = PInvoke.OpenProcess_SafeHandle(
                        Windows.Win32.System.Threading.PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION,
                        false,
                        processId);

                    if (hProcess.IsInvalid)
                        return true;

                    using (hProcess)
                    {
                        // Get process path
                        var pathBuffer = new char[260];
                        uint size = (uint)pathBuffer.Length;
                        
                        fixed (char* pPath = pathBuffer)
                        {
                            if (PInvoke.QueryFullProcessImageName(hProcess, 0, new PWSTR(pPath), ref size))
                            {
                                string processPath = new string(pathBuffer, 0, (int)size);
                                string processName = Path.GetFileNameWithoutExtension(processPath);

                                // Skip AppLock itself unless requested
                                if (!includeSelf && processName.Equals("AppLock", StringComparison.OrdinalIgnoreCase))
                                    return true;

                                // For explorer.exe specifically: ONLY enumerate actual File Explorer folder windows (CabinetWClass)
                                if (processName.Equals("explorer", StringComparison.OrdinalIgnoreCase))
                                {
                                    var clsBuffer = new char[256];
                                    fixed (char* pCls = clsBuffer)
                                    {
                                        int clsLen = PInvoke.GetClassName(hwnd, new PWSTR(pCls), clsBuffer.Length);
                                        string clsName = clsLen > 0 ? new string(clsBuffer, 0, clsLen) : string.Empty;
                                        if (!clsName.Equals("CabinetWClass", StringComparison.OrdinalIgnoreCase))
                                            return true;
                                    }
                                }

                                // Handle UWP apps (ApplicationFrameHost)
                                bool isUwp = uwpResolver.IsApplicationFrameHost(processPath);
                                string originalFramePath = processPath;
                                if (isUwp)
                                {
                                    // Resolve to actual UWP app
                                    var (actualTitle, actualPath) = uwpResolver.ResolveUwpWindow(hwnd);
                                    
                                    if (!string.IsNullOrEmpty(actualTitle))
                                        title = actualTitle;
                                    
                                    if (!string.IsNullOrEmpty(actualPath))
                                    {
                                        processPath = actualPath;
                                        processName = Path.GetFileNameWithoutExtension(actualPath);
                                    }
                                    else
                                    {
                                        // Try AUMID — more reliable than title-splitting
                                        var aumid = uwpResolver.GetAppUserModelId(hwnd);
                                        if (!string.IsNullOrEmpty(aumid))
                                        {
                                            processPath = aumid; // ViewModel detects "contains _ and !" as UWP
                                            var pkgPart = aumid.Split('_')[0];
                                            processName = pkgPart.Contains('.')
                                                ? pkgPart.Substring(pkgPart.LastIndexOf('.') + 1)
                                                : pkgPart;
                                        }
                                        else
                                        {
                                            // processPath stays as ApplicationFrameHost.exe (ViewModel detects this too)
                                            // Use window title as processName (best we can do without AUMID)
                                            processName = !string.IsNullOrEmpty(title) ? title : processName;
                                        }
                                    }

                                    System.Diagnostics.Debug.WriteLine($"[UWP] 0x{hwnd.Value:X} title='{title}' proc='{processName}' path='{processPath}'");
                                }

                                var window = new RunningWindow
                                {
                                    Handle = (nint)hwnd.Value,
                                    WindowTitle = title,
                                    ProcessName = processName,
                                    ProcessPath = processPath,
                                    ProcessId = (int)processId,
                                    Icon = loadIcons ? ExtractIcon(processPath) : null
                                };

                                windows.Add(window);
                            }
                        }
                    }
                }
                catch
                {
                    // Skip windows we can't access
                }

                return true;
            }, IntPtr.Zero);
        }

        return windows.OrderBy(w => w.ProcessName).ToList();
    }

    private readonly Dictionary<string, BitmapImage> _iconCache = new(StringComparer.OrdinalIgnoreCase);

    public BitmapImage? GetIcon(string? path, string? processName = null)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            var icon = ExtractIcon(path);
            if (icon != null)
                return icon;
        }

        if (!string.IsNullOrWhiteSpace(processName) && _iconCache.TryGetValue(processName, out var cached))
        {
            return cached;
        }

        return null;
    }

    public BitmapImage? ExtractIcon(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        // Check cache first
        if (_iconCache.TryGetValue(path, out var cachedIcon))
            return cachedIcon;

        try
        {
            // File existence check
            if (!File.Exists(path))
            {
                System.Diagnostics.Debug.WriteLine($"ExtractIcon: File not found - {path}");
                return null;
            }

            System.Diagnostics.Debug.WriteLine($"ExtractIcon: Extracting from {path}");

            SHFILEINFOW fileInfo = default;
            unsafe
            {
                fixed (char* pPath = path)
                {
                    var result = PInvoke.SHGetFileInfo(
                        pPath,
                        0,
                        &fileInfo,
                        (uint)sizeof(SHFILEINFOW),
                        SHGFI_FLAGS.SHGFI_ICON | SHGFI_FLAGS.SHGFI_LARGEICON);

                    if (result != 0 && !fileInfo.hIcon.IsNull)
                    {
                        try
                        {
                            using var icon = System.Drawing.Icon.FromHandle(fileInfo.hIcon.Value);
                            using var bitmap = icon.ToBitmap();
                            using var stream = new MemoryStream();
                            bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
                            stream.Position = 0;

                            var bitmapImage = new BitmapImage();
                            bitmapImage.SetSource(stream.AsRandomAccessStream());

                            // Cache the icon
                            _iconCache[path] = bitmapImage;
                            var processName = Path.GetFileNameWithoutExtension(path);
                            if (!string.IsNullOrWhiteSpace(processName))
                            {
                                _iconCache[processName] = bitmapImage;
                            }
                            
                            System.Diagnostics.Debug.WriteLine($"ExtractIcon: Success for {Path.GetFileName(path)}");
                            return bitmapImage;
                        }
                        finally
                        {
                            PInvoke.DestroyIcon(fileInfo.hIcon);
                        }
                    }
                    else
                    {
                        System.Diagnostics.Debug.WriteLine($"ExtractIcon: SHGetFileInfo returned 0 or null icon for {path}");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"ExtractIcon: Exception for {path}: {ex.Message}");
        }

        return null;
    }
}
