using System;
using System.Runtime.InteropServices;

namespace AppLock.Views.TabGroups;

/// <summary>
/// Lightweight dark-themed Win32 modal dialog for renaming the active Tab Group tab.
/// </summary>
internal static class RenameTabDialog
{
    private const string ClassName = "AppLock_TabGroups_RenameDialog_v1";
    private const int IdEdit = 101;
    private const int IdOk = 102;
    private const int IdReset = 103;
    private const int IdCancel = 104;

    private const uint WS_POPUP = 0x80000000;
    private const uint WS_CAPTION = 0x00C00000;
    private const uint WS_SYSMENU = 0x00080000;
    private const uint WS_VISIBLE = 0x10000000;
    private const uint WS_CHILD = 0x40000000;
    private const uint WS_BORDER = 0x00800000;
    private const uint WS_TABSTOP = 0x00010000;
    private const uint WS_EX_DLGMODALFRAME = 0x00000001;
    private const uint WS_EX_TOPMOST = 0x00000008;
    private const uint ES_AUTOHSCROLL = 0x0080;
    private const uint BS_DEFPUSHBUTTON = 0x0001;
    private const uint BS_PUSHBUTTON = 0x0000;

    private const uint WM_COMMAND = 0x0111;
    private const uint WM_CLOSE = 0x0010;
    private const uint WM_DESTROY = 0x0002;
    private const uint WM_CTLCOLORSTATIC = 0x0138;
    private const uint WM_CTLCOLOREDIT = 0x0133;
    private const uint WM_CTLCOLORDLG = 0x0136;
    private const uint WM_SETFONT = 0x0030;
    private const uint EM_SETSEL = 0x00B1;
    private const uint BM_CLICK = 0x00F5;
    private const int WM_KEYDOWN = 0x0100;
    private const int VK_RETURN = 0x0D;
    private const int VK_ESCAPE = 0x1B;
    private const int PM_REMOVE = 0x0001;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_CAPTION_COLOR = 35;

    private static bool _classRegistered;
    private static WndProcDelegate? _wndProcRef;

    private static bool _done;
    private static bool _accepted;
    private static bool _resetRequested;
    private static string _resultText = string.Empty;
    private static IntPtr _hEdit;
    private static IntPtr _bgBrush;
    private static IntPtr _editBrush;
    private static IntPtr _font;

    /// <summary>
    /// Shows the rename dialog centered on <paramref name="ownerHwnd"/>.
    /// Returns (accepted, newTitle): if accepted and newTitle is empty/null, caller should clear CustomTitle.
    /// </summary>
    public static (bool Accepted, bool Reset, string NewTitle) Show(IntPtr ownerHwnd, string currentLabel, string originalTitle)
    {
        EnsureClassRegistered();

        _done = false;
        _accepted = false;
        _resetRequested = false;
        _resultText = currentLabel;
        _bgBrush = CreateSolidBrush(0x00202020);
        _editBrush = CreateSolidBrush(0x002E2E2E);
        _font = CreateFontW(-14, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");

        int dlgW = 420;
        int dlgH = 158;
        int x = 200;
        int y = 200;
        if (ownerHwnd != IntPtr.Zero && GetWindowRect(ownerHwnd, out var ownerRect))
        {
            x = ownerRect.Left + Math.Max(0, (ownerRect.Right - ownerRect.Left - dlgW) / 2);
            y = ownerRect.Top + Math.Max(0, (ownerRect.Bottom - ownerRect.Top - dlgH) / 2);
        }

        IntPtr hDlg = CreateWindowExW(
            WS_EX_DLGMODALFRAME | WS_EX_TOPMOST,
            ClassName,
            "Rename Tab",
            WS_POPUP | WS_CAPTION | WS_SYSMENU | WS_VISIBLE,
            x, y, dlgW, dlgH,
            ownerHwnd, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);

        if (hDlg == IntPtr.Zero)
        {
            CleanupGdi();
            return (false, false, string.Empty);
        }

        try
        {
            int dark = 1;
            DwmSetWindowAttribute(hDlg, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
            int cap = 0x001E1E1E;
            DwmSetWindowAttribute(hDlg, DWMWA_CAPTION_COLOR, ref cap, sizeof(int));
        }
        catch { }

        IntPtr hInst = GetModuleHandleW(null);
        string hint = string.IsNullOrWhiteSpace(originalTitle)
            ? "Custom tab name:"
            : $"Custom tab name (default: {(originalTitle.Length > 34 ? originalTitle[..31] + "..." : originalTitle)}):";

        IntPtr hLabel = CreateWindowExW(0, "STATIC", hint, WS_CHILD | WS_VISIBLE, 16, 14, dlgW - 48, 22, hDlg, IntPtr.Zero, hInst, IntPtr.Zero);
        _hEdit = CreateWindowExW(0, "EDIT", currentLabel, WS_CHILD | WS_VISIBLE | WS_BORDER | WS_TABSTOP | ES_AUTOHSCROLL, 16, 40, dlgW - 48, 28, hDlg, new IntPtr(IdEdit), hInst, IntPtr.Zero);
        IntPtr hReset = CreateWindowExW(0, "BUTTON", "Reset", WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_PUSHBUTTON, 16, 80, 82, 30, hDlg, new IntPtr(IdReset), hInst, IntPtr.Zero);
        IntPtr hOk = CreateWindowExW(0, "BUTTON", "Rename", WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_DEFPUSHBUTTON, dlgW - 210, 80, 88, 30, hDlg, new IntPtr(IdOk), hInst, IntPtr.Zero);
        IntPtr hCancel = CreateWindowExW(0, "BUTTON", "Cancel", WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_PUSHBUTTON, dlgW - 114, 80, 82, 30, hDlg, new IntPtr(IdCancel), hInst, IntPtr.Zero);

        foreach (var ctrl in new[] { hLabel, _hEdit, hReset, hOk, hCancel })
        {
            if (ctrl != IntPtr.Zero && _font != IntPtr.Zero)
                SendMessageW(ctrl, WM_SETFONT, _font, new IntPtr(1));
        }

        if (ownerHwnd != IntPtr.Zero) EnableWindow(ownerHwnd, false);
        SetForegroundWindow(hDlg);
        SetFocus(_hEdit);
        SendMessageW(_hEdit, EM_SETSEL, IntPtr.Zero, new IntPtr(-1));

        while (!_done && GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            if (msg.message == WM_KEYDOWN)
            {
                int vk = msg.wParam.ToInt32();
                if (vk == VK_RETURN)
                {
                    SendMessageW(hDlg, WM_COMMAND, new IntPtr(IdOk), IntPtr.Zero);
                    continue;
                }
                if (vk == VK_ESCAPE)
                {
                    SendMessageW(hDlg, WM_COMMAND, new IntPtr(IdCancel), IntPtr.Zero);
                    continue;
                }
            }

            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }

        if (ownerHwnd != IntPtr.Zero)
        {
            EnableWindow(ownerHwnd, true);
            SetForegroundWindow(ownerHwnd);
        }

        if (IsWindow(hDlg)) DestroyWindow(hDlg);
        CleanupGdi();
        return (_accepted, _resetRequested, _resultText.Trim());
    }

    private static void CleanupGdi()
    {
        if (_bgBrush != IntPtr.Zero) { DeleteObject(_bgBrush); _bgBrush = IntPtr.Zero; }
        if (_editBrush != IntPtr.Zero) { DeleteObject(_editBrush); _editBrush = IntPtr.Zero; }
        if (_font != IntPtr.Zero) { DeleteObject(_font); _font = IntPtr.Zero; }
        _hEdit = IntPtr.Zero;
    }

    private static void EnsureClassRegistered()
    {
        if (_classRegistered) return;
        _wndProcRef = StaticWndProc;
        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = _wndProcRef,
            hInstance = GetModuleHandleW(null),
            hCursor = LoadCursorW(IntPtr.Zero, new IntPtr(32512)),
            lpszClassName = ClassName
        };
        RegisterClassExW(ref wc);
        _classRegistered = true;
    }

    private static IntPtr StaticWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WM_CTLCOLORDLG:
            case WM_CTLCOLORSTATIC:
                SetTextColor(wParam, 0x00EAEAEA);
                SetBkColor(wParam, 0x00202020);
                return _bgBrush;
            case WM_CTLCOLOREDIT:
                SetTextColor(wParam, 0x00FFFFFF);
                SetBkColor(wParam, 0x002E2E2E);
                return _editBrush;
            case WM_COMMAND:
            {
                int id = wParam.ToInt32() & 0xFFFF;
                if (id == IdOk)
                {
                    _resultText = ReadWindowText(_hEdit);
                    _accepted = true;
                    _done = true;
                    return IntPtr.Zero;
                }
                if (id == IdReset)
                {
                    _resetRequested = true;
                    _accepted = true;
                    _resultText = string.Empty;
                    _done = true;
                    return IntPtr.Zero;
                }
                if (id == IdCancel)
                {
                    _accepted = false;
                    _done = true;
                    return IntPtr.Zero;
                }
                break;
            }
            case WM_CLOSE:
                _accepted = false;
                _done = true;
                return IntPtr.Zero;
            case WM_DESTROY:
                return IntPtr.Zero;
        }
        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private static string ReadWindowText(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero) return string.Empty;
        int len = GetWindowTextLengthW(hWnd);
        if (len <= 0) return string.Empty;
        var sb = new System.Text.StringBuilder(len + 1);
        GetWindowTextW(hWnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public WndProcDelegate lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool EnableWindow(IntPtr hWnd, bool bEnable);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr SetFocus(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern int GetMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG lpMsg);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessageW(ref MSG lpMsg);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLengthW(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr hWnd, System.Text.StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll")] private static extern IntPtr LoadCursorW(IntPtr hInstance, IntPtr lpCursorName);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateSolidBrush(uint crColor);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(IntPtr hdc, uint color);
    [DllImport("gdi32.dll")] private static extern uint SetBkColor(IntPtr hdc, uint color);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFontW(int cHeight, int cWidth, int cEscapement, int cOrientation, int cWeight, uint bItalic, uint bUnderline, uint bStrikeOut, uint iCharSet, uint iOutPrecision, uint iClipPrecision, uint iQuality, uint iPitchAndFamily, string pszFaceName);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? lpModuleName);
}
