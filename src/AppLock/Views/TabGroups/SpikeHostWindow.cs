using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AppLock.Models.TabGroups;
using AppLock.Services.TabGroups;

namespace AppLock.Views.TabGroups;

/// <summary>
/// Minimal Win32 host window for the Milestone 1 Tab Groups spike.
/// Owns a simple painted horizontal tab strip at the top and hosts reparented child windows
/// underneath it in either "Place tabs above" or "Integrate" mode.
/// </summary>
public sealed class SpikeHostWindow : IDisposable
{
    private const string HostClassName = "AppLock_TabGroups_SpikeHost_v1";
    private const int TabStripHeight = 36;
    private const int TabPaddingX = 12;

    private const uint WS_OVERLAPPEDWINDOW = 0x00CF0000;
    private const uint WS_CLIPCHILDREN = 0x02000000;
    private const uint WM_DESTROY = 0x0002;
    private const uint WM_SIZE = 0x0005;
    private const uint WM_PAINT = 0x000F;
    private const uint WM_CLOSE = 0x0010;
    private const uint WM_LBUTTONDOWN = 0x0201;
    private const uint WM_ERASEBKGND = 0x0014;
    private const int SW_SHOW = 5;
    private const int TRANSPARENT = 1;

    private static bool _classRegistered;
    private static WndProcDelegate? _wndProcRef;
    private static readonly Dictionary<IntPtr, SpikeHostWindow> _instances = new();

    private readonly WindowReparentingService _reparenting = new();
    private readonly List<ReparentedWindowSnapshot> _tabs = new();
    private readonly List<(int Left, int Right)> _tabHitRects = new();
    private readonly Action _panicCloseCallback;
    private int _activeIndex;
    private bool _disposed;

    public IntPtr Handle { get; private set; }
    public TabPlacement Placement { get; }
    public IReadOnlyList<ReparentedWindowSnapshot> Tabs => _tabs;

    public event EventHandler? HostClosed;

    public SpikeHostWindow(TabPlacement placement, int x = 140, int y = 120, int width = 1040, int height = 680)
    {
        Placement = placement;
        EnsureClassRegistered();

        Handle = CreateWindowExW(
            0,
            HostClassName,
            $"AppLock Tab Groups Spike ({placement}) — Beta",
            WS_OVERLAPPEDWINDOW | WS_CLIPCHILDREN,
            x, y, width, height,
            IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);

        if (Handle == IntPtr.Zero)
            throw new InvalidOperationException($"CreateWindowExW failed: {Marshal.GetLastWin32Error()}");

        _instances[Handle] = this;
        _panicCloseCallback = DisposeWithoutRestoringAgain;
        PanicRestoreService.Shared.RegisterHostCloseCallback(_panicCloseCallback);

        ShowWindow(Handle, SW_SHOW);
        UpdateWindow(Handle);
    }

    public ReparentOperationResult AddWindow(IntPtr childHwnd)
    {
        GetClientRect(Handle, out var rect);
        int contentWidth = Math.Max(200, rect.Right - rect.Left);
        int contentHeight = Math.Max(150, rect.Bottom - rect.Top - TabStripHeight);

        var result = _reparenting.ReparentIntoHost(
            childHwnd,
            Handle,
            Placement,
            0,
            TabStripHeight,
            contentWidth,
            contentHeight);

        if (result.Succeeded && result.Snapshot != null)
        {
            _tabs.Add(result.Snapshot);
            PanicRestoreService.Shared.Track(result.Snapshot);
            _activeIndex = _tabs.Count - 1;
            LayoutActiveTab();
            InvalidateRect(Handle, IntPtr.Zero, false);
        }

        return result;
    }

    public void SwitchToTab(int index)
    {
        if (index < 0 || index >= _tabs.Count) return;
        _activeIndex = index;
        LayoutActiveTab();
        InvalidateRect(Handle, IntPtr.Zero, false);
    }

    private void LayoutActiveTab()
    {
        if (Handle == IntPtr.Zero) return;
        GetClientRect(Handle, out var rect);
        int width = Math.Max(100, rect.Right - rect.Left);
        int height = Math.Max(80, rect.Bottom - rect.Top - TabStripHeight);

        for (int i = 0; i < _tabs.Count; i++)
        {
            IntPtr hChild = new(_tabs[i].Handle);
            bool visible = i == _activeIndex;
            WindowReparentingService.PositionChildInHost(hChild, 0, TabStripHeight, width, height, visible);
        }
    }

    private void RestoreAllHostedTabs()
    {
        foreach (var snap in _tabs)
        {
            PanicRestoreService.Shared.Untrack(snap.Handle);
            _reparenting.RestoreWindow(snap);
        }
        _tabs.Clear();
    }

    private void DisposeWithoutRestoringAgain()
    {
        if (_disposed) return;
        _disposed = true;
        _tabs.Clear();
        if (Handle != IntPtr.Zero)
        {
            IntPtr h = Handle;
            Handle = IntPtr.Zero;
            _instances.Remove(h);
            DestroyWindow(h);
        }
        HostClosed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        PanicRestoreService.Shared.UnregisterHostCloseCallback(_panicCloseCallback);
        RestoreAllHostedTabs();
        if (Handle != IntPtr.Zero)
        {
            IntPtr h = Handle;
            Handle = IntPtr.Zero;
            _instances.Remove(h);
            DestroyWindow(h);
        }
        HostClosed?.Invoke(this, EventArgs.Empty);
    }

    private void OnPaint()
    {
        IntPtr hdc = BeginPaint(Handle, out var ps);
        try
        {
            GetClientRect(Handle, out var rect);
            int width = rect.Right - rect.Left;

            // Strip background (#202020)
            var stripRect = new RECT { Left = 0, Top = 0, Right = width, Bottom = TabStripHeight };
            IntPtr bgBrush = CreateSolidBrush(0x00242424);
            FillRect(hdc, ref stripRect, bgBrush);
            DeleteObject(bgBrush);

            SetBkMode(hdc, TRANSPARENT);
            _tabHitRects.Clear();

            int x = 6;
            for (int i = 0; i < _tabs.Count; i++)
            {
                bool active = i == _activeIndex;
                string label = string.IsNullOrWhiteSpace(_tabs[i].WindowTitle)
                    ? _tabs[i].ProcessName
                    : $"{_tabs[i].ProcessName}: {_tabs[i].WindowTitle}";
                if (label.Length > 28) label = label[..25] + "...";

                int tabWidth = Math.Min(240, Math.Max(110, label.Length * 7 + TabPaddingX * 2));
                var tabRect = new RECT { Left = x, Top = 4, Right = x + tabWidth, Bottom = TabStripHeight };
                _tabHitRects.Add((tabRect.Left, tabRect.Right));

                // BGR color order for COLORREF
                uint color = active ? 0x00464646u : 0x002E2E2Eu;
                IntPtr tabBrush = CreateSolidBrush(color);
                FillRect(hdc, ref tabRect, tabBrush);
                DeleteObject(tabBrush);

                if (active)
                {
                    var accent = new RECT { Left = x, Top = TabStripHeight - 2, Right = x + tabWidth, Bottom = TabStripHeight };
                    IntPtr accentBrush = CreateSolidBrush(0x00D47800u); // Windows Blue #0078D4 in BGR
                    FillRect(hdc, ref accent, accentBrush);
                    DeleteObject(accentBrush);
                }

                SetTextColor(hdc, active ? 0x00FFFFFFu : 0x00CCCCCCu);
                var textRect = new RECT { Left = x + 8, Top = 10, Right = x + tabWidth - 8, Bottom = TabStripHeight - 2 };
                DrawTextW(hdc, label, label.Length, ref textRect, 0x00008024); // DT_SINGLELINE | DT_VCENTER | DT_END_ELLIPSIS

                x += tabWidth + 4;
            }

            if (_tabs.Count == 0)
            {
                SetTextColor(hdc, 0x00AAAAAAu);
                var hintRect = new RECT { Left = 12, Top = 8, Right = width - 12, Bottom = TabStripHeight - 4 };
                string hint = "No grouped windows yet.";
                DrawTextW(hdc, hint, hint.Length, ref hintRect, 0x00000024);
            }
        }
        finally
        {
            EndPaint(Handle, ref ps);
        }
    }

    private void OnLeftButtonDown(int x, int y)
    {
        if (y > TabStripHeight) return;
        for (int i = 0; i < _tabHitRects.Count; i++)
        {
            if (x >= _tabHitRects[i].Left && x <= _tabHitRects[i].Right)
            {
                SwitchToTab(i);
                return;
            }
        }
    }

    private static void EnsureClassRegistered()
    {
        if (_classRegistered) return;
        _wndProcRef = StaticWndProc;
        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            style = 0x0003, // CS_HREDRAW | CS_VREDRAW
            lpfnWndProc = _wndProcRef,
            hInstance = GetModuleHandleW(null),
            hCursor = LoadCursorW(IntPtr.Zero, new IntPtr(32512)), // IDC_ARROW
            lpszClassName = HostClassName
        };
        RegisterClassExW(ref wc);
        _classRegistered = true;
    }

    private static IntPtr StaticWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (_instances.TryGetValue(hWnd, out var self))
        {
            switch (msg)
            {
                case WM_SIZE:
                    self.LayoutActiveTab();
                    return IntPtr.Zero;
                case WM_ERASEBKGND:
                    return new IntPtr(1);
                case WM_PAINT:
                    self.OnPaint();
                    return IntPtr.Zero;
                case WM_LBUTTONDOWN:
                    int x = unchecked((short)(lParam.ToInt64() & 0xFFFF));
                    int y = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));
                    self.OnLeftButtonDown(x, y);
                    return IntPtr.Zero;
                case WM_CLOSE:
                    self.Dispose();
                    return IntPtr.Zero;
                case WM_DESTROY:
                    _instances.Remove(hWnd);
                    return IntPtr.Zero;
            }
        }
        return DefWindowProcW(hWnd, msg, wParam, lParam);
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
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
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

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool UpdateWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool InvalidateRect(IntPtr hWnd, IntPtr lpRect, bool bErase);

    [DllImport("user32.dll")]
    private static extern IntPtr BeginPaint(IntPtr hWnd, out PAINTSTRUCT lpPaint);

    [DllImport("user32.dll")]
    private static extern bool EndPaint(IntPtr hWnd, ref PAINTSTRUCT lpPaint);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadCursorW(IntPtr hInstance, IntPtr lpCursorName);

    [DllImport("user32.dll")]
    private static extern int FillRect(IntPtr hDC, ref RECT lprc, IntPtr hbr);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int DrawTextW(IntPtr hdc, string lpchText, int cchText, ref RECT lprc, uint format);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateSolidBrush(uint crColor);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll")]
    private static extern int SetBkMode(IntPtr hdc, int iBkMode);

    [DllImport("gdi32.dll")]
    private static extern uint SetTextColor(IntPtr hdc, uint color);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);
}
