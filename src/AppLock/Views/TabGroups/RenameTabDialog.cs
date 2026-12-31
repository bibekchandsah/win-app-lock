using System;
using System.Runtime.InteropServices;
using System.Text;

namespace AppLock.Views.TabGroups;

/// <summary>
/// Lightweight dark-themed Win32 modal dialog for renaming a Tab Group tab.
/// Uses owner-drawn dark buttons, dark WM_ERASEBKGND, and proper Ctrl+Backspace word deletion.
/// </summary>
internal static class RenameTabDialog
{
    private const string ClassName = "AppLock_TabGroups_RenameDialog_v2";
    private const int IdEdit = 101;
    private const int IdOk = 102;
    private const int IdReset = 103;
    private const int IdCancel = 104;

    private const uint WS_POPUP = 0x80000000;
    private const uint WS_CAPTION = 0x00C00000;
    private const uint WS_SYSMENU = 0x00080000;
    private const uint WS_VISIBLE = 0x10000000;
    private const uint WS_CHILD = 0x40000000;
    private const uint WS_TABSTOP = 0x00010000;
    private const uint WS_EX_DLGMODALFRAME = 0x00000001;
    private const uint WS_EX_TOPMOST = 0x00000008;
    private const uint ES_AUTOHSCROLL = 0x0080;
    private const uint BS_OWNERDRAW = 0x000B;

    private const uint WM_PAINT = 0x000F;
    private const uint WM_ERASEBKGND = 0x0014;
    private const uint WM_DRAWITEM = 0x002B;
    private const uint WM_COMMAND = 0x0111;
    private const uint WM_CLOSE = 0x0010;
    private const uint WM_DESTROY = 0x0002;
    private const uint WM_CTLCOLORSTATIC = 0x0138;
    private const uint WM_CTLCOLOREDIT = 0x0133;
    private const uint WM_CTLCOLORDLG = 0x0136;
    private const uint WM_SETFONT = 0x0030;
    private const uint EM_GETSEL = 0x00B0;
    private const uint EM_SETSEL = 0x00B1;
    private const uint EM_REPLACESEL = 0x00C2;
    private const int WM_KEYDOWN = 0x0100;
    private const int VK_BACK = 0x08;
    private const int VK_RETURN = 0x0D;
    private const int VK_CONTROL = 0x11;
    private const int VK_ESCAPE = 0x1B;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_CAPTION_COLOR = 35;
    private const int DWMWA_TEXT_COLOR = 36;
    private const int TRANSPARENT = 1;
    private const int PS_SOLID = 0;
    private const uint ODS_SELECTED = 0x0001;
    private const uint ODS_FOCUS = 0x0010;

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
    private static IntPtr _fontBold;
    private static RECT _editBorderRect;

    private static uint _accentBgr = 0x00D47800u;
    private static uint _accentPressedBgr = 0x00A65E00u;

    private static void LoadSystemAccentColor()
    {
        try
        {
            var c = AppLock.MainWindow.GetWindowAccentColor();
            _accentBgr = (uint)((c.B << 16) | (c.G << 8) | c.R);
            byte pr = (byte)(c.R * 0.78);
            byte pg = (byte)(c.G * 0.78);
            byte pb = (byte)(c.B * 0.78);
            _accentPressedBgr = (uint)((pb << 16) | (pg << 8) | pr);
        }
        catch
        {
            _accentBgr = 0x00D47800u;
            _accentPressedBgr = 0x00A65E00u;
        }
    }

    public static (bool Accepted, bool Reset, string NewTitle) Show(IntPtr ownerHwnd, string currentLabel, string originalTitle)
    {
        EnsureClassRegistered();
        LoadSystemAccentColor();

        _done = false;
        _accepted = false;
        _resetRequested = false;
        _resultText = currentLabel;
        _bgBrush = CreateSolidBrush(0x00202020);
        _editBrush = CreateSolidBrush(0x002C2C2E);
        _font = CreateFontW(-14, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
        _fontBold = CreateFontW(-14, 0, 0, 0, 600, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");

        int dlgW = 420;
        int dlgH = 162;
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
            int txt = 0x00EAEAEA;
            DwmSetWindowAttribute(hDlg, DWMWA_TEXT_COLOR, ref txt, sizeof(int));
        }
        catch { }

        GetClientRect(hDlg, out var client);
        int cw = client.Right - client.Left;

        IntPtr hInst = GetModuleHandleW(null);
        string hint = string.IsNullOrWhiteSpace(originalTitle)
            ? "Custom tab name:"
            : $"Custom tab name (default: {(originalTitle.Length > 34 ? originalTitle[..31] + "..." : originalTitle)}):";

        int editLeft = 18;
        int editTop = 44;
        int editW = cw - 36;
        int editH = 24;
        _editBorderRect = new RECT
        {
            Left = editLeft - 4,
            Top = editTop - 4,
            Right = editLeft + editW + 4,
            Bottom = editTop + editH + 4
        };

        IntPtr hLabel = CreateWindowExW(0, "STATIC", hint, WS_CHILD | WS_VISIBLE, 16, 14, cw - 32, 22, hDlg, IntPtr.Zero, hInst, IntPtr.Zero);
        _hEdit = CreateWindowExW(0, "EDIT", currentLabel, WS_CHILD | WS_VISIBLE | WS_TABSTOP | ES_AUTOHSCROLL, editLeft, editTop, editW, editH, hDlg, new IntPtr(IdEdit), hInst, IntPtr.Zero);

        int btnY = 86;
        IntPtr hReset = CreateWindowExW(0, "BUTTON", "Reset", WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_OWNERDRAW, 16, btnY, 82, 30, hDlg, new IntPtr(IdReset), hInst, IntPtr.Zero);
        IntPtr hOk = CreateWindowExW(0, "BUTTON", "Rename", WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_OWNERDRAW, cw - 196, btnY, 88, 30, hDlg, new IntPtr(IdOk), hInst, IntPtr.Zero);
        IntPtr hCancel = CreateWindowExW(0, "BUTTON", "Cancel", WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_OWNERDRAW, cw - 98, btnY, 82, 30, hDlg, new IntPtr(IdCancel), hInst, IntPtr.Zero);

        foreach (var ctrl in new[] { hLabel, _hEdit, hReset, hOk, hCancel })
        {
            if (ctrl != IntPtr.Zero && _font != IntPtr.Zero)
                SendMessageW(ctrl, WM_SETFONT, _font, new IntPtr(1));
        }

        if (ownerHwnd != IntPtr.Zero) EnableWindow(ownerHwnd, false);
        SetForegroundWindow(hDlg);
        SetFocus(_hEdit);
        SendMessageW(_hEdit, EM_SETSEL, IntPtr.Zero, new IntPtr(-1));
        InvalidateRect(hDlg, IntPtr.Zero, true);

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
                if (vk == VK_BACK && msg.hwnd == _hEdit && (GetKeyState(VK_CONTROL) & 0x8000) != 0)
                {
                    DeletePreviousWordInEdit(_hEdit);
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

    private static void DeletePreviousWordInEdit(IntPtr hEdit)
    {
        if (hEdit == IntPtr.Zero) return;
        SendMessageW(hEdit, EM_GETSEL, out uint start, out uint end);
        if (start != end)
        {
            SendMessageW(hEdit, EM_REPLACESEL, new IntPtr(1), string.Empty);
            return;
        }
        if (start == 0) return;

        string text = ReadWindowText(hEdit);
        int caret = (int)Math.Min(start, (uint)text.Length);
        int pos = caret;

        // Skip whitespace directly before caret
        while (pos > 0 && char.IsWhiteSpace(text[pos - 1]))
            pos--;

        // Skip the previous word characters
        while (pos > 0 && !char.IsWhiteSpace(text[pos - 1]) && !IsWordBoundaryPunctuation(text[pos - 1]))
            pos--;

        // If caret was immediately after punctuation, delete that punctuation run too
        if (pos == caret && pos > 0)
        {
            while (pos > 0 && IsWordBoundaryPunctuation(text[pos - 1]))
                pos--;
        }

        SendMessageW(hEdit, EM_SETSEL, new IntPtr(pos), new IntPtr(caret));
        SendMessageW(hEdit, EM_REPLACESEL, new IntPtr(1), string.Empty);
    }

    private static bool IsWordBoundaryPunctuation(char c) =>
        c is '/' or '\\' or '-' or '_' or '.' or ':' or ',' or ';' or '(' or ')' or '[' or ']';

    private static void CleanupGdi()
    {
        if (_bgBrush != IntPtr.Zero) { DeleteObject(_bgBrush); _bgBrush = IntPtr.Zero; }
        if (_editBrush != IntPtr.Zero) { DeleteObject(_editBrush); _editBrush = IntPtr.Zero; }
        if (_font != IntPtr.Zero) { DeleteObject(_font); _font = IntPtr.Zero; }
        if (_fontBold != IntPtr.Zero) { DeleteObject(_fontBold); _fontBold = IntPtr.Zero; }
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
            case WM_ERASEBKGND:
            {
                GetClientRect(hWnd, out var rc);
                FillRect(wParam, ref rc, _bgBrush);
                return new IntPtr(1);
            }
            case WM_PAINT:
            {
                IntPtr hdc = BeginPaint(hWnd, out var ps);
                try
                {
                    GetClientRect(hWnd, out var rc);
                    FillRect(hdc, ref rc, _bgBrush);
                    DrawRoundedBox(hdc, _editBorderRect, 6, 0x002C2C2Eu, 0x004A4A4Eu);
                }
                finally
                {
                    EndPaint(hWnd, ref ps);
                }
                return IntPtr.Zero;
            }
            case WM_DRAWITEM:
            {
                var dis = Marshal.PtrToStructure<DRAWITEMSTRUCT>(lParam);
                bool isPrimary = dis.CtlID == IdOk;
                bool pressed = (dis.itemState & ODS_SELECTED) != 0;
                bool focused = (dis.itemState & ODS_FOCUS) != 0;

                // Paint the button's entire rectangle with dialog background so rounded corners never show white.
                FillRect(dis.hDC, ref dis.rcItem, _bgBrush);

                uint fill = isPrimary
                    ? (pressed ? _accentPressedBgr : _accentBgr)
                    : (pressed ? 0x003E3E42u : 0x002D2D30u);
                uint border = isPrimary
                    ? (focused ? 0x00FFFFFFu : _accentBgr)
                    : (focused ? 0x007A7A80u : 0x00444448u);

                DrawRoundedBox(dis.hDC, dis.rcItem, 6, fill, border);
                SetBkMode(dis.hDC, TRANSPARENT);
                SetTextColor(dis.hDC, 0x00FFFFFFu);
                IntPtr f = isPrimary && _fontBold != IntPtr.Zero ? _fontBold : _font;
                IntPtr oldFont = f != IntPtr.Zero ? SelectObject(dis.hDC, f) : IntPtr.Zero;

                string text = dis.CtlID switch
                {
                    IdOk => "Rename",
                    IdReset => "Reset",
                    _ => "Cancel"
                };
                var textRect = dis.rcItem;
                DrawTextW(dis.hDC, text, text.Length, ref textRect, 0x00000025); // DT_SINGLELINE | DT_CENTER | DT_VCENTER

                if (oldFont != IntPtr.Zero) SelectObject(dis.hDC, oldFont);
                return new IntPtr(1);
            }
            case WM_CTLCOLORDLG:
            case WM_CTLCOLORSTATIC:
                SetTextColor(wParam, 0x00EAEAEA);
                SetBkColor(wParam, 0x00202020);
                return _bgBrush;
            case WM_CTLCOLOREDIT:
                SetTextColor(wParam, 0x00FFFFFF);
                SetBkColor(wParam, 0x002C2C2E);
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

    private static void DrawRoundedBox(IntPtr hdc, RECT r, int radius, uint fillBgr, uint borderBgr)
    {
        IntPtr brush = CreateSolidBrush(fillBgr);
        IntPtr pen = CreatePen(PS_SOLID, 1, borderBgr);
        IntPtr oldBrush = SelectObject(hdc, brush);
        IntPtr oldPen = SelectObject(hdc, pen);
        RoundRect(hdc, r.Left, r.Top, r.Right, r.Bottom, radius, radius);
        SelectObject(hdc, oldBrush);
        SelectObject(hdc, oldPen);
        DeleteObject(brush);
        DeleteObject(pen);
    }

    private static string ReadWindowText(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero) return string.Empty;
        int len = GetWindowTextLengthW(hWnd);
        if (len <= 0) return string.Empty;
        var sb = new StringBuilder(len + 1);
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

    [StructLayout(LayoutKind.Sequential)]
    private struct PAINTSTRUCT
    {
        public IntPtr hdc;
        public bool fErase;
        public RECT rcPaint;
        public bool fRestore;
        public bool fIncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] rgbReserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DRAWITEMSTRUCT
    {
        public uint CtlType;
        public uint CtlID;
        public uint itemID;
        public uint itemAction;
        public uint itemState;
        public IntPtr hwndItem;
        public IntPtr hDC;
        public RECT rcItem;
        public IntPtr itemData;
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
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern bool InvalidateRect(IntPtr hWnd, IntPtr lpRect, bool bErase);
    [DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr hWnd, out PAINTSTRUCT lpPaint);
    [DllImport("user32.dll")] private static extern bool EndPaint(IntPtr hWnd, ref PAINTSTRUCT lpPaint);
    [DllImport("user32.dll")] private static extern int FillRect(IntPtr hDC, ref RECT lprc, IntPtr hbr);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int DrawTextW(IntPtr hdc, string lpchText, int cchText, ref RECT lprc, uint format);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageW(IntPtr hWnd, uint msg, out uint wParam, out uint lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageW(IntPtr hWnd, uint msg, IntPtr wParam, string lParam);
    [DllImport("user32.dll")] private static extern int GetMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG lpMsg);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessageW(ref MSG lpMsg);
    [DllImport("user32.dll")] private static extern short GetKeyState(int nVirtKey);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLengthW(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll")] private static extern IntPtr LoadCursorW(IntPtr hInstance, IntPtr lpCursorName);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateSolidBrush(uint crColor);
    [DllImport("gdi32.dll")] private static extern IntPtr CreatePen(int iStyle, int cWidth, uint color);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);
    [DllImport("gdi32.dll")] private static extern bool RoundRect(IntPtr hdc, int left, int top, int right, int bottom, int width, int height);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
    [DllImport("gdi32.dll")] private static extern int SetBkMode(IntPtr hdc, int iBkMode);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(IntPtr hdc, uint color);
    [DllImport("gdi32.dll")] private static extern uint SetBkColor(IntPtr hdc, uint color);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFontW(int cHeight, int cWidth, int cEscapement, int cOrientation, int cWeight, uint bItalic, uint bUnderline, uint bStrikeOut, uint iCharSet, uint iOutPrecision, uint iClipPrecision, uint iQuality, uint iPitchAndFamily, string pszFaceName);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? lpModuleName);
}
