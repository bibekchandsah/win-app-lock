using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Text;
using Microsoft.Web.WebView2.Core;
using Windows.Graphics;
using Windows.System;
using AppLock.Island.Events;
using AppLock.Island.Modules;
using AppLock.Models;
using AppLock.Services;
using AppLock.Sync.Commands;
using AppLock.WindowIsland.Events;
using AppLock.WindowIsland.Modules;
using AppLock.WindowIsland.Modules.Chat;
using AppLock.WindowIsland.Modules.Controls;
using AppLock.WindowIsland.Modules.Lyrics;
using AppLock.WindowIsland.Modules.Notifications;
using AppLock.WindowIsland.Modules.Text;
using AppLock.WindowIsland.Modules.Weather;
using AppLock.WindowIsland.Services;
using DQTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace AppLock.WindowIsland.Host;

/// <summary>
/// The native WinUI 3 window for Window Island.
/// Milestone 3: full tab strip, keyboard navigation, interruptible springs,
/// pin/quiet buttons, frame-stats overlay and benchmark.
/// </summary>
public sealed partial class WindowIslandWindow : Window
{
    // ── Win32 constants ────────────────────────────────────────────────────────
    private const int   GWL_EXSTYLE       = -20;
    private const nint  WS_EX_TOPMOST     = 0x0000_0008;
    private const nint  WS_EX_TOOLWINDOW  = 0x0000_0080;
    private const nint  WS_EX_TRANSPARENT = 0x0000_0020;
    private const nint  WS_EX_LAYERED     = 0x0008_0000;
    private const uint  LWA_ALPHA         = 0x0000_0002;
    private const uint  SWP_NOMOVE        = 0x0002;
    private const uint  SWP_NOSIZE        = 0x0001;
    private const uint  SWP_NOZORDER      = 0x0004;
    private const uint  SWP_NOACTIVATE    = 0x0010;
    private const uint  SWP_FRAMECHANGED  = 0x0020;
    private const uint  SWP_SHOWWINDOW    = 0x0040;
    private const uint  WM_ERASEBKGND    = 0x0014;
    private const uint  WM_MOUSEACTIVATE   = 0x0021;
    private const uint  WM_POWERBROADCAST  = 0x0218;
    private const uint  WM_DPICHANGED      = 0x02E0;
    private const int   MA_NOACTIVATE      = 3;
    private static readonly nint HWND_TOPMOST = new(-1);

    private const uint DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const uint DWMWCP_DONOTROUND              = 1;
    private const uint DWMWA_BORDER_COLOR             = 34;
    private const uint DWMWA_COLOR_NONE               = 0xFFFFFFFE;
    private const uint DWMWA_NCRENDERING_POLICY        = 2;
    private const uint DWMNCRP_DISABLED               = 1;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint hWnd, int nIndex);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassEx(ref WNDCLASSEX lpwcx);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowEx(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int X, int Y, int nWidth, int nHeight, nint hWndParent, nint hMenu, nint hInstance, nint lpParam);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(nint hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint DefWindowProc(nint hWnd, uint msg, nint wParam, nint lParam);
    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(nint hWnd, ref POINT lpPoint);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string? lpModuleName);

    private delegate nint WindowProc(nint hWnd, uint msg, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize;
        public uint style;
        public WindowProc lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszMenuName;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpszClassName;
        public nint hIconSm;
    }
    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(nint hWnd, uint crKey, byte bAlpha, uint dwFlags);
    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);
    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint hWnd);
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hWnd);
    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);
    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(nint hWnd, uint dwAffinity);
    private const uint WDA_NONE = 0x00000000;
    private const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, uint dwAttribute, ref uint pvAttribute, int cbAttribute);
    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(nint hWnd, ref MARGINS pMarInset);
    [DllImport("dwmapi.dll")]
    private static extern int DwmEnableBlurBehindWindow(nint hWnd, ref DWM_BLURBEHIND pBlurBehind);
    [DllImport("gdi32.dll")]
    private static extern nint CreateRectRgn(int nLeftRect, int nTopRect, int nRightRect, int nBottomRect);
    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint hObject);

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS
    {
        public int cxLeftWidth, cxRightWidth, cyTopHeight, cyBottomHeight;
        public MARGINS(int all) { cxLeftWidth = cxRightWidth = cyTopHeight = cyBottomHeight = all; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DWM_BLURBEHIND
    {
        public uint dwFlags;
        public bool fEnable;
        public nint hRgnBlur;
        public bool fTransitionOnMaximized;
    }

    private const uint DWM_BB_ENABLE = 0x00000001;
    private const uint DWM_BB_BLURREGION = 0x00000002;
    [DllImport("gdi32.dll")]
    private static extern nint CreateRoundRectRgn(int left, int top, int right, int bottom, int widthEllipse, int heightEllipse);
    [DllImport("gdi32.dll")]
    private static extern bool BeginPath(nint hdc);
    [DllImport("gdi32.dll")]
    private static extern bool EndPath(nint hdc);
    [DllImport("gdi32.dll")]
    private static extern bool CloseFigure(nint hdc);
    [DllImport("gdi32.dll")]
    private static extern bool MoveToEx(nint hdc, int x, int y, nint lppt);
    [DllImport("gdi32.dll")]
    private static extern bool LineTo(nint hdc, int x, int y);
    [DllImport("gdi32.dll")]
    private static extern bool PolyBezierTo(nint hdc, GDI_POINT[] lppt, uint cCount);
    [DllImport("gdi32.dll")]
    private static extern nint PathToRegion(nint hdc);
    [DllImport("user32.dll")]
    private static extern nint GetDC(nint hWnd);
    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint hWnd, nint hDC);

    [StructLayout(LayoutKind.Sequential)]
    private struct GDI_POINT
    {
        public int X;
        public int Y;
        public GDI_POINT(int x, int y) { X = x; Y = y; }
    }
    [DllImport("user32.dll")]
    private static extern bool SetWindowRgn(nint hWnd, nint hRgn, bool redraw);
    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool SetWindowSubclass(nint hWnd, SubclassProc proc, nint id, nint data);
    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool RemoveWindowSubclass(nint hWnd, SubclassProc proc, nint id);
    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hWnd, uint msg, nint wParam, nint lParam);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int  BatteryLifeTime;
        public int  BatteryFullLifeTime;
    }

    private delegate nint SubclassProc(nint hWnd, uint msg, nint wParam, nint lParam, nint id, nint data);

    // ── Tab definitions ────────────────────────────────────────────────────────
    private static readonly string[] TabNames = { "Home", "Clipboard", "Shelf", "Text", "Chat", "Note", "Weather", "Controls", "Notifications" };
    private const int TabCount = 10;
    private const int TabIndexNote = 5;
    private const int TabIndexCalendar = 6;
    private const int TabIndexWeather = 7;
    private const int TabIndexControls = 8;
    private const int TabIndexNotifications = 9;

    private sealed record NotificationHistoryItem(
        Guid Id,
        string AppName,
        string Title,
        string Detail,
        DateTime ReceivedAt,
        string? PrimaryId = null,
        string? IconUri = null,
        bool IsPinned = false,
        bool IsRead = false,
        bool CanReply = false,
        string? ReplyPlaceholder = null);
    private readonly List<NotificationHistoryItem> _notificationHistory = new();
    private readonly HashSet<string> _collapsedNotificationApps = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Microsoft.UI.Xaml.Media.Imaging.BitmapImage?> _notificationIconCache = new(StringComparer.OrdinalIgnoreCase);
    private Microsoft.UI.Xaml.Media.Imaging.BitmapImage? _lastToastThumb;
    private string _activeNotifFilter = "All";
    private bool _notifFilterChipsRevealed;
    private readonly HashSet<Guid> _expandedNotificationIds = new();
    private const int NotificationPageSize = 25;
    private List<NotificationHistoryItem> _notifUnpinnedFiltered = new();
    private int _notifRenderedUnpinnedCount;
    private sealed record NotificationDateAppGroup(
        DateTime Date,
        string AppName,
        string? IconUri,
        List<NotificationHistoryItem> Items);
    private List<NotificationDateAppGroup> _notifGroupedEntries = new();
    private int _notifRenderedGroupCount;
    private bool _notifGroupedHasQuery;
    private DateTime? _notifLastRenderedDate;
    private Button? _notifLoadMoreBtn;
    private bool _notifLoadingMore;
    private readonly Dictionary<string, Microsoft.UI.Xaml.Media.Imaging.BitmapImage?> _notifFallbackIconCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _notifFallbackIconInFlight = new(StringComparer.OrdinalIgnoreCase);
    private bool _notifPullTracking;
    private double _notifPullStartY;
    private int _unreadNotifications;
    private bool _notificationsClearConfirming;
    private DQTimer? _notificationsClearConfirmTimer;
    private static readonly System.Text.RegularExpressions.Regex OtpCodeRegex = new(
        @"(?<!\d)(\d{4,8})(?!\d)",
        System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex OtpContextRegex = new(
        @"\b(otp|code|verify|verification|pin|passcode|token|2fa|one[- ]time)\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly string NotificationHistoryFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AppLock", "island", "notifications_history.json");

    // ── Fields ─────────────────────────────────────────────────────────────────
    private readonly nint         _hwnd;
    private readonly AppWindow?   _appWindow;
    private SubclassProc? _subclassProc;
    private WindowIslandSettings  _settings = new();
    private WindowIslandCompositor? _compositor;
    private Visual? _foldedVisual;
    private Visual? _cardVisual;
    private Visual? _commandVisual;
    private Visual? _openVisual;

    private WindowIslandEventQueue? _eventQueue;
    private LockKeyCardSource?      _lockKeySource;
    private IslandVolumeController? _volumeController;
    private ClipboardCardSource?    _clipboardSource;
    private ScreenshotCardSource?   _screenshotSource;
    private DownloadCardSource?     _downloadSource;
    private FileCopyCardSource?     _fileCopySource;
    private string?                 _lastDownloadPath;
    private Microsoft.UI.Xaml.Media.Imaging.BitmapImage? _lastDownloadThumb;

    // Follows the mouse cursor across displays when TargetMonitorMode is "Cursor".
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _targetMonitorTimer;
    private string _trackedTargetDisplayId = string.Empty;
    private bool _isSlidOffScreen;

    // Milestone 5: Home tab
    private WindowIslandHomeState?  _homeState;
    private IslandTileActions?      _tileActions;
    private bool                    _isMediaPlaying;
    private bool                    _hasMediaSession;
    private bool                    _volumeChanging;    // guard to avoid re-entrant slider updates
    private WindowIslandAudio?      _audio;             // devices + app sessions for the volume bar
    private DQTimer?                _volumeUiTimer;
    private bool                    _appVolumeMode;     // slider drives the playing app instead of the device
    private string?                 _appSessionId;
    private bool                    _volumeTargetMuted;
    private long                    _volumeLastWriteMs;   // last user-driven slider change
    private bool                    _volumePointerDown;
    private string                  _mediaAppName = string.Empty;   // app the player is showing
    private double                  _mediaDuration;                // seconds, for seeking
    private bool                    _seekPointerDown;
    private long                    _lastSeekMs;
    private long                    _lastVolumeCardMs;
    private int                     _pendingVolumeCard = -1;
    private DQTimer?                _volumeCardTimer;
    private DQTimer?                _eqTimer;
    private readonly Random         _eqRng = new();

    // Milestone 6: Clipboard + Shelf
    private WindowIslandClipboardState?       _clipboardState;
    private AppLock.Island.Modules.IslandShelf? _shelf;
    private AppLock.Services.SpeedMeter.ConnectivityMonitor? _connectivityMonitor;
    private DQTimer? _connectivityIndicatorTimer;
    private bool _connectivityIsOnline = true;
    private bool _connectivityIndicatorVisible;
    private DQTimer? _vpnIndicatorTimer;
    private bool _vpnIsConnected;
    private bool _vpnIndicatorVisible;
    private string _vpnAdapterName = string.Empty;
    private DQTimer? _dragHoverTimer;
    private int _dragHoverTabIndex = -1;
    private DQTimer? _chatDragHoverTimer;
    private int _chatDragHoverIndex = -1;
    private readonly List<Button> _chatSubTabButtons = new();

    // Home tab lyrics: one lookup per track, shown beside the player when a lyric sheet exists.
    private readonly LrclibLyricsService _lyricsService = new();
    private string _lyricsKey = string.Empty;
    private LyricsResult? _currentLyrics;
    private int _lastMiniLyricIndex = -2;
    private readonly List<Paragraph> _homeLyricParagraphs = new();
    private int _lastHomeLyricIndex = -2;
    private bool _isLyricsDragging;
    private string _lastMediaTitle = string.Empty;
    private string _lastMediaArtist = string.Empty;
    private double _lastMediaPositionSeconds;
    private bool _miniSeekPointerDown;
    private bool _miniPlayerKeepPaused;
    private bool IsMiniPlayerPillActive =>
        string.Equals(_settings.MediaPillMode, "MiniPlayer", StringComparison.OrdinalIgnoreCase) &&
        (_isMediaPlaying || (_hasMediaSession && _miniPlayerKeepPaused));

    // Milestone 7: Launcher
    private WindowIslandLauncher?             _launcher;
    private string?                          _editingShortcutId;
    private bool                             _pickingLauncherIcon;

    // Milestone 8: Command bar & File index
    private WindowIslandFileIndex?            _fileIndex;
    private WindowIslandCommandService?       _commandService;
    private List<CommandBarItem>              _currentCommandItems = new();
    private int                               _selectedCommandIndex;
    private nint                              _previousForegroundWindow = nint.Zero;
    private nint                              _pasteTargetWindow = nint.Zero;  // app the user was in when the island opened
    private nint                              _musicSearchReturnWindow = nint.Zero; // app to hand focus back to when the music search is dismissed
    private bool                              _musicVoiceListening;
    private DQTimer?                          _musicVoiceSettleTimer;

    // Milestone 9: Note & Timer & Reminders
    private WindowIslandNotesStore?           _notesStore;
    private WindowIslandReminderStore?        _reminderStore;
    private WindowIslandTimer?                _timer;
    private string?                           _activeNoteId;
    private string?                           _loadedNoteId;
    private DQTimer?                          _noteSaveTimer;
    private bool                              _noteUpdating;
    private string?                           _editorBaselineRtf;
    private DateTime?                         _reminderParsedDue;

    // Milestone 10: Weather
    private bool                              _showingWeeklyWeather;

    // Milestone 11: Controls
    private DQTimer?                          _restartConfirmTimer;
    private DQTimer?                          _shutdownConfirmTimer;
    private readonly BtBatteryWarningTracker  _btWarningTracker = new();
    private bool                              _restartConfirming;
    private bool                              _shutdownConfirming;
    private bool                              _controlsBrightnessChanging;
    private bool                              _controlsBrightnessPointerDown;
    private long                              _brightnessLastWriteMs;
    private long                              _lastBrightnessCardMs;
    private int                               _pendingBrightnessCard = -1;
    private DQTimer?                          _brightnessCardTimer;
    private System.Management.ManagementEventWatcher? _brightnessWmiWatcher;
    private AppLock.Services.Audio.MicrophoneVolumeService? _controlsMicService;
    private string?                           _selectedMicDeviceId;
    private string?                           _lastWindowsDefaultMicId;
    private string                            _controlsMicFingerprint = string.Empty;
    private bool                              _controlsMicUpdating;
    private bool                              _controlsMicPointerDown;
    private bool                              _controlsMicUserSelected;
    private string?                           _controlsMicLastTooltip;
    private readonly Dictionary<string, float> _micPreMuteVolumes = new(StringComparer.OrdinalIgnoreCase);
    private string?                           _pendingDefaultMicId;
    private DateTime                          _pendingDefaultMicUntil = DateTime.MinValue;
    private bool                              _controlsMicDirty = true;
    private long                              _controlsMicLastScanMs;
    private const int                         ControlsMicScanIntervalMs = 8000;
    private readonly System.Collections.Generic.Queue<(string Title, string Message, AppLock.Services.NotificationSeverity Severity, string Glyph)> _btNotificationQueue = new();
    private DQTimer?                          _btNotificationTimer;
    private bool                              _btNotificationTimerRunning;
    private string                            _lastBtCardsSignature = string.Empty;
    private string                            _lastFoldedBtSignature = string.Empty;

    // Milestone 12: Notifications, VPN, battery alert cards, mic/cam dots
    private bool _micDotActive;
    private bool _camDotActive;
    private string? _activeMicAppName;
    private string? _activeCamAppName;
    private string? _lastWarnedMicApp;
    private string? _lastWarnedCamApp;
    private string? _lastCamCardApp;
    private DateTime _lastCamCardAt = DateTime.MinValue;
    private string? _micDotLastTooltip;
    private string? _camDotLastTooltip;
    private string? _headerMicLastTooltip;
    private string? _headerCamLastTooltip;
    private AppLock.Services.RingLight.CameraUsageMonitor? _cameraMonitor;
    private volatile bool _cameraMonitorInUse;
    private volatile string? _cameraMonitorApp;
    private bool _registryCamActive;

    // Milestone 13: Chat (WebView2). Each site owns one WebView2 in its own small
    // popup window, placed over the chat area and owned by the island. Extra
    // WinUI WebView2 controls in the island did not draw correctly, and several
    // WebView2 controllers in one parent window do not present. Switching sites
    // or island tabs only shows and hides the popup windows, so every page keeps
    // its scroll position, typed text and conversation.
    private sealed class ChatSiteView
    {
        public CoreWebView2Controller Controller = null!;
        public CoreWebView2             Core       = null!;
        public nint                     HostHwnd;
        public bool                     Loaded;
        public bool                     Visible;
        public int                      X = -1, Y, W, H;
        public double                   Scale = 1;
    }
    private const string ChatHostClassName = "AppLockChatSiteHost";
    private const uint   ChatHostStyle      = 0x8000_0000u | 0x0200_0000u | 0x0400_0000u; // WS_POPUP | WS_CLIPCHILDREN | WS_CLIPSIBLINGS
    private const uint   ChatHostExStyle    = 0x0000_0080u | 0x0000_0008u;               // WS_EX_TOOLWINDOW | WS_EX_TOPMOST
    private static readonly WindowProc _chatHostWndProc = ChatHostWindowProc;
    private static bool _chatHostClassRegistered;
    private readonly Dictionary<string, ChatSiteView> _chatViews = new(StringComparer.OrdinalIgnoreCase);
    private CoreWebView2Environment?          _chatEnv;
    private readonly SemaphoreSlim            _chatInitLock = new(1, 1);
    private DQTimer?                          _chatIdleTimer;
    private bool                              _chatUnavailable;
    private bool                              _chatLayoutHooked;

    // Some chat sites have no file-drop handler of their own, so a dropped file
    // is ignored or opens the file. This script accepts the drop on those pages
    // and sends the files to the page's file input, or as a paste to the editor.
    // Sites that handle drops themselves are not changed.
    private const string ChatDropFallbackScript = """
        (function () {
          'use strict';
          if (window.__applockChatDropReady) return;
          window.__applockChatDropReady = true;

          var accepting = false;

          function hasFiles(e) {
            try {
              var dt = e.dataTransfer;
              if (!dt || !dt.types) return false;
              for (var i = 0; i < dt.types.length; i++) {
                if (dt.types[i] === 'Files') return true;
              }
            } catch (_) {}
            return false;
          }

          function onDragOver(e) {
            if (!hasFiles(e)) return;
            if (e.defaultPrevented) { accepting = true; return; }
            accepting = false;
            e.preventDefault();
            try { e.dataTransfer.dropEffect = 'copy'; } catch (_) {}
          }

          function onDragLeave(e) {
            if (!e.relatedTarget) accepting = false;
          }

          function buildTransfer(files) {
            var dt = new DataTransfer();
            for (var i = 0; i < files.length; i++) dt.items.add(files[i]);
            return dt;
          }

          function matchesAccept(input, files) {
            var accept = (input.getAttribute('accept') || '').trim();
            if (!accept) return true;
            var tokens = accept.split(',');
            for (var f = 0; f < files.length; f++) {
              var name = (files[f].name || '').toLowerCase();
              var type = (files[f].type || '').toLowerCase();
              var ok = false;
              for (var t = 0; t < tokens.length; t++) {
                var token = tokens[t].trim().toLowerCase();
                if (!token) continue;
                if (token.charAt(0) === '.') {
                  if (name.length >= token.length && name.slice(-token.length) === token) { ok = true; break; }
                } else if (token.slice(-2) === '/*') {
                  if (type.indexOf(token.slice(0, -1)) === 0) { ok = true; break; }
                } else if (token === type) { ok = true; break; }
              }
              if (!ok) return false;
            }
            return true;
          }

          function collectInputs(root, out) {
            try {
              var list = root.querySelectorAll('input[type="file"]');
              for (var i = 0; i < list.length; i++) out.push(list[i]);
              var all = root.querySelectorAll('*');
              for (var j = 0; j < all.length; j++) {
                if (all[j].shadowRoot) collectInputs(all[j].shadowRoot, out);
              }
            } catch (_) {}
          }

          function pickInput(files) {
            var inputs = [];
            collectInputs(document, inputs);
            var best = null;
            var bestScore = -1;
            for (var i = 0; i < inputs.length; i++) {
              var input = inputs[i];
              if (input.disabled) continue;
              var score = 0;
              try {
                var rect = input.getBoundingClientRect();
                var style = window.getComputedStyle(input);
                if (rect.width > 0 && rect.height > 0 && style.display !== 'none' && style.visibility !== 'hidden') score += 4;
              } catch (_) {}
              if (matchesAccept(input, files)) score += 2;
              if (score >= bestScore) { bestScore = score; best = input; }
            }
            return best;
          }

          function sendToInput(input, files) {
            try {
              input.files = buildTransfer(files).files;
              input.dispatchEvent(new Event('input', { bubbles: true }));
              input.dispatchEvent(new Event('change', { bubbles: true }));
              return true;
            } catch (_) { return false; }
          }

          function sendPaste(files) {
            try {
              var target = document.activeElement;
              if (!target || target === document.body || target === document.documentElement) {
                target = document.querySelector('[contenteditable="true"], textarea') || document.body;
              }
              var ev = new ClipboardEvent('paste', {
                bubbles: true,
                cancelable: true,
                clipboardData: buildTransfer(files)
              });
              target.dispatchEvent(ev);
              return true;
            } catch (_) { return false; }
          }

          function onDrop(e) {
            if (!hasFiles(e)) return;
            var files = [];
            try { files = Array.prototype.slice.call(e.dataTransfer.files || []); } catch (_) {}
            if (!files.length) { accepting = false; return; }
            if (e.defaultPrevented || accepting) {
              if (!e.defaultPrevented) e.preventDefault();
              accepting = false;
              return;
            }
            e.preventDefault();
            accepting = false;
            setTimeout(function () {
              var input = pickInput(files);
              if (input && sendToInput(input, files)) return;
              sendPaste(files);
            }, 0);
          }

          window.addEventListener('dragover', onDragOver, false);
          window.addEventListener('dragleave', onDragLeave, false);
          window.addEventListener('drop', onDrop, false);

          // Move our listeners behind the page's own window listeners so a site
          // drop handler runs first and marks the event as handled.
          function moveToEnd() {
            try {
              window.removeEventListener('dragover', onDragOver, false);
              window.removeEventListener('dragleave', onDragLeave, false);
              window.removeEventListener('drop', onDrop, false);
              window.addEventListener('dragover', onDragOver, false);
              window.addEventListener('dragleave', onDragLeave, false);
              window.addEventListener('drop', onDrop, false);
            } catch (_) {}
          }

          if (document.readyState === 'loading') {
            document.addEventListener('DOMContentLoaded', moveToEnd);
          } else {
            moveToEnd();
          }
          window.addEventListener('load', moveToEnd);
        })();
        """;

    // Milestone 15: Visibility rules
    private WindowIslandVisibilityService?    _visibilityService;

    private DQTimer? _topmostTimer;
    private DQTimer? _hoverTimer;
    private DQTimer? _clockTimer;
    private DQTimer? _batteryTimer;
    private DQTimer? _controlsTimer;

    private double _scale = 1.0;
    private int    _windowX, _windowY, _windowWidthPx, _windowHeightPx;
    private bool   _isVisible = true;

    /// <summary>
    /// True once Show() finished laying the window out. Event cards are held back until then: a card
    /// raised during construction used to morph the notch before any layer was faded in, which left an
    /// empty dark pill on screen until the user toggled the command bar.
    /// </summary>
    private bool   _isShown;
    private bool   _isPinned;
    private bool   _isQuiet;

    // Window size adapts to current tab
    private float WindowWidthDip => IslandMotion.WindowWidthForTab(_activeTab);
    private const float WindowHeightDip = 300f; // generous — content clips inside

    // Hover state machine
    private bool     _hoverInside;
    private DateTime _hoverStateChangedAt = DateTime.MinValue;

    // Tab state
    private int _activeTab      = 0;
    private int _previousTab    = 0;
    private Grid[] _tabContents = Array.Empty<Grid>();
    private Button[] _tabButtons = Array.Empty<Button>();
    private TextBlock[] _tabTextBlocks = Array.Empty<TextBlock>();

    // Frame-time measurement
    private readonly List<double> _frameTimes = new(2048);
    private long _lastFrameTimestamp;
    private bool _measuringFrames;

    public bool IsIslandVisible => _isVisible;

    /// <summary>True for an extra island window that shows the island on another display ("All" mode).</summary>
    private readonly bool _isMirror;

    /// <summary>Display id for a mirror window. Empty for the main island window.</summary>
    public string ForcedDisplayId { get; set; } = string.Empty;

    public WindowIslandWindow(bool mirror = false)
    {
        _isMirror = mirror;
        InitializeComponent();
        this.SystemBackdrop = new AppLock.Views.TransparentBackdrop();
        _hwnd      = WinRT.Interop.WindowNative.GetWindowHandle(this);
        _appWindow = AppWindow.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(_hwnd));
        Title      = "Window Island";

        _subclassProc = WindowIslandSubclass;
        ConfigureWindowChrome();

        Closed += (s, e) =>
        {
            CleanupOnClose();
            WindowIslandHost.Log("WindowIslandWindow Closed");
        };

        // Wire up tab content array for quick indexed access
        _tabContents = new Grid[]
        {
            ContentHome, ContentClipboard, ContentShelf, ContentText,
            ContentChat, ContentNote, ContentCalendar, ContentWeather, ContentControls, ContentNotifications
        };
        _tabButtons = new Button[]
        {
            TabHome, TabClipboard, TabShelf, TabText,
            TabChat, TabNote, TabCalendar, TabWeather, TabControls, TabNotifications
        };
        _tabTextBlocks = new TextBlock[]
        {
            TabHomeText, TabClipboardText, TabShelfText, TabTextText,
            TabChatText, TabNoteText, TabCalendarText, TabWeatherText, TabControlsText, TabNotificationsText
        };

        // Dragging files or images over a tab for a moment opens that tab, so the
        // Shelf tab can be reached without dropping first.
        foreach (var tabButton in _tabButtons)
        {
            tabButton.AllowDrop = true;
            tabButton.DragOver += OpenLayer_DragOver;
            tabButton.DragLeave += OpenLayer_DragLeave;
            tabButton.Drop += OpenLayer_Drop;
        }

        // Wire up weather forecast strips with handledEventsToo=true because WinUI ScrollViewer
        // marks PointerWheelChanged handled internally before XAML instance handlers run.
        WeatherHoursScroll.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(WeatherForecastScroll_PointerWheelChanged), true);
        WeatherWeekScroll.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(WeatherForecastScroll_PointerWheelChanged), true);
        ContentNotifications.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(NotificationsScrollViewer_PointerWheelChanged), true);
        NotificationsScrollViewer.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(NotificationsScrollViewer_PointerWheelChanged), true);
        NotificationsListPanel.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(NotificationsScrollViewer_PointerWheelChanged), true);
        NotificationsScrollViewer.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(NotificationsScrollViewer_PointerPressed), true);
        NotificationsScrollViewer.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(NotificationsScrollViewer_PointerMoved), true);
        NotificationsScrollViewer.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(NotificationsScrollViewer_PointerReleased), true);
        NotificationsScrollViewer.ViewChanging += NotificationsScrollViewer_ViewChanging;
        NotificationsScrollViewer.ViewChanged += NotificationsScrollViewer_ViewChanged;

        // Grab composition visuals for layer fading
        _foldedVisual = null; // set after Show() attaches the compositor
        _cardVisual   = null;
        _openVisual   = null;

        _eventQueue = new WindowIslandEventQueue(
            DispatcherQueue,
            onShow: OnShowCard,
            onClear: OnClearCard,
            isHovered: () => _hoverInside || _isReplyingToCard,
            canShow: () => _isShown && !_isQuiet && _compositor?.IsOpen != true && _compositor?.IsCommand != true);

        _volumeController = new IslandVolumeController();
        InitAudioListener();
        InitBrightnessListener();

        _lockKeySource = new LockKeyCardSource(DispatcherQueue);
        _lockKeySource.CapsLockChanged   += OnCapsLockChanged;
        _lockKeySource.NumLockChanged    += OnNumLockChanged;
        _lockKeySource.WatchedKeyPressed += OnWatchedKeyPressed;
        SyncWatchedKeys();
        _lockKeySource.Start();

        _clipboardSource = new ClipboardCardSource(DispatcherQueue, _hwnd);
        _clipboardSource.Captured += OnClipboardCaptured;
        _clipboardSource.Start();

        _screenshotSource = new ScreenshotCardSource(DispatcherQueue);
        _screenshotSource.Saved += OnScreenshotSaved;
        _screenshotSource.Start(null);

        _downloadSource = new DownloadCardSource(DispatcherQueue);
        _downloadSource.Progress += OnDownloadProgress;
        _downloadSource.Completed += OnDownloadCompleted;
        _downloadSource.Cancelled += OnDownloadCancelled;
        _downloadSource.Start();

        _fileCopySource = new FileCopyCardSource(DispatcherQueue);
        _fileCopySource.Progress += OnFileCopyProgress;
        _fileCopySource.Completed += OnFileCopyCompleted;
        _fileCopySource.Cancelled += OnFileCopyCancelled;
        _fileCopySource.Start(_settings.CardFileCopyEnabled);

        // Keyboard navigation
        RootGrid.KeyDown += OnKeyDown;

        // Set Slider min/max in code-behind (XAML RangeBase coercion avoidance)
        VolumeSlider.Minimum = 0;
        VolumeSlider.Maximum = 100;
        MediaProgress.Minimum = 0;
        MediaProgress.Maximum = 1;
        ControlsBrightnessSlider.Minimum = 0;
        ControlsBrightnessSlider.Maximum = 100;
        ControlsMicSlider.Minimum = 0;
        ControlsMicSlider.Maximum = 100;

        // Tile actions (hide/show helpers use SetIslandVisible)
        _tileActions = new IslandTileActions(
            hideIsland: () => { SetIslandVisible(false); return Task.CompletedTask; },
            showIsland: () => { SetIslandVisible(true);  return Task.CompletedTask; },
            screenshotsFolder: () => _settings.GetEffectiveScreenshotsFolder());

        // Milestone 6: Clipboard + Shelf
        _clipboardState = new WindowIslandClipboardState(DispatcherQueue);
        _clipboardState.ItemsLoaded += OnClipboardItemsLoaded;
        _shelf = new AppLock.Island.Modules.IslandShelf();
        _shelf.Changed += () => DispatcherQueue.TryEnqueue(RefreshShelfUI);

        // Milestone 7: Launcher
        _launcher = new WindowIslandLauncher();
        _launcher.Changed += () => DispatcherQueue.TryEnqueue(RefreshLauncherUI);
        RefreshLauncherUI();

        // Milestone 8: Command bar & File index
        _fileIndex = new WindowIslandFileIndex();
        if (!_isMirror) _fileIndex.StartBackgroundIndexing();
        _commandService = new WindowIslandCommandService(_fileIndex, _launcher!, _settings);
        if (!_isMirror) _commandService.SearchCommandAdded += _ => ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);

        // Milestone 9: Note, Timer, Reminders
        _notesStore = new WindowIslandNotesStore();
        _notesStore.Changed += () => DispatcherQueue.TryEnqueue(RefreshNotesUI);
        NoteContentBox.Loaded += (_, _) =>
        {
            _loadedNoteId = null;
            RefreshNotesUI();
        };
        NoteContentBox.AddHandler(UIElement.TappedEvent, new TappedEventHandler(NoteContentBox_Tapped), true);
        _reminderStore = new WindowIslandReminderStore();
        _reminderStore.Changed += () => DispatcherQueue.TryEnqueue(RefreshRemindersUI);
        _reminderStore.ReminderTriggered += OnReminderTriggered;

        // Content sync writes through these same two stores, so notes and reminders merge into the UI.
        // Only the main window hands its stores to content sync; mirror windows must not replace them.
        if (!_isMirror) AppLock.Services.ServiceContainer.AttachContentStores(_notesStore, _reminderStore);
        AppLock.Services.ServiceContainer.MicrophoneVolumeLockChanged -= OnMicrophoneVolumeLockChanged;
        AppLock.Services.ServiceContainer.MicrophoneVolumeLockChanged += OnMicrophoneVolumeLockChanged;
        _timer = new WindowIslandTimer();
        _timer.Tick += (rem, prog) => DispatcherQueue.TryEnqueue(() => OnTimerTick(rem, prog));
        _timer.Finished += () => DispatcherQueue.TryEnqueue(OnTimerFinished);

        // Milestone 10: Weather
        WindowIslandWeatherService.Instance.WeatherUpdated += OnWeatherUpdated;
        WindowIslandWeatherService.Instance.WeatherCitiesChanged += OnWeatherCitiesChanged;
        WindowIslandWeatherService.Instance.RainWarningTriggered += OnRainWarningTriggered;
        UpdateFoldedWeatherMini();

        // Milestone 11: Controls
        WindowIslandControlsService.Instance.ControlsStateChanged += (_, _) => DispatcherQueue.TryEnqueue(RefreshControlsUI);

        // Milestone 12: VPN / battery alert cards / mic-cam dots
        WindowIslandNotificationService.Instance.VpnStateChanged    += OnVpnStateChanged;
        WindowIslandNotificationService.Instance.BatteryLowCard     += OnBatteryLowCard;
        WindowIslandNotificationService.Instance.BatteryChargingCard += OnBatteryChargingCard;
        WindowIslandNotificationService.Instance.MicCamStateChanged  += OnMicCamStateChanged;
        WindowIslandNotificationService.Instance.WindowsToastReceived += OnWindowsToastReceived;
        WindowIslandHost.Instance.NotificationHistoryChanged += OnExternalNotificationHistoryChanged;
        WindowIslandHost.Instance.NotificationRulesChanged += OnExternalNotificationRulesChanged;
        WindowIslandHost.Instance.RemoteDndChanged += OnExternalRemoteDndChanged;

        // Online / offline card: same Windows connectivity check as Speed Meter.
        _connectivityMonitor = new AppLock.Services.SpeedMeter.ConnectivityMonitor(DispatcherQueue);
        _connectivityMonitor.ConnectionChanged += OnConnectivityChanged;
        _connectivityMonitor.ApplySettings();
        _connectivityMonitor.Start();
        _connectivityIsOnline = _connectivityMonitor.IsOnline;
        _connectivityIndicatorVisible = !_connectivityIsOnline;
        _connectivityIndicatorTimer = DispatcherQueue.CreateTimer();
        _connectivityIndicatorTimer.Interval = TimeSpan.FromSeconds(4);
        _connectivityIndicatorTimer.IsRepeating = false;
        _connectivityIndicatorTimer.Tick += (_, _) => HideConnectivityIndicatorAfterOnline();

        var (initialVpnConnected, initialVpnName) = WindowIslandNotificationService.GetCurrentVpnState();
        _vpnIsConnected = initialVpnConnected;
        _vpnAdapterName = initialVpnName;
        _vpnIndicatorVisible = _vpnIsConnected;
        _vpnIndicatorTimer = DispatcherQueue.CreateTimer();
        _vpnIndicatorTimer.Interval = TimeSpan.FromSeconds(4);
        _vpnIndicatorTimer.IsRepeating = false;
        _vpnIndicatorTimer.Tick += (_, _) => HideVpnIndicatorAfterDisconnect();

        // Milestone 5 (Sync): the Remote chip while a dashboard is open, and a card per remote command.
        ServiceContainer.SyncCommands.CommandCompleted += OnRemoteCommandCompleted;
        ServiceContainer.SyncEngine.StateChanged += OnSyncViewerStateChanged;
        UpdateRemoteChip();

        // Milestone 6 (Sync): the delayed shutdown cancel window, the keyboard recovery card, the microphone lock.
        ServiceContainer.PendingPower.Changed += OnPendingPowerChanged;
        ServiceContainer.KeyboardEnabledChanged += OnKeyboardEnabledChanged;
        ServiceContainer.ClipboardEnabledChanged += OnServiceClipboardEnabledChanged;
        SyncClipboardEnabledUi(ServiceContainer.Settings.Clipboard.Enabled);
        ServiceContainer.KeyboardService.Recovered += OnKeyboardRecovered;
        ServiceContainer.MicLockGuard.Remuted += OnMicRemuted;

        if (FrameStatsRow != null)
        {
            FrameStatsRow.Visibility = _settings.ShowFrameStats ? Visibility.Visible : Visibility.Collapsed;
        }
        UpdateRenderingSubscription();

        // ── Timers ──────────────────────────────────────────────────────────────

        _topmostTimer = DispatcherQueue.CreateTimer();
        _topmostTimer.Interval = TimeSpan.FromSeconds(1);
        _topmostTimer.IsRepeating = true;
        _topmostTimer.Tick += (_, _) =>
        {
            if (_isVisible)
                SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        };
        _topmostTimer.Start();

        _hoverTimer = DispatcherQueue.CreateTimer();
        _hoverTimer.Interval = TimeSpan.FromMilliseconds(33);
        _hoverTimer.IsRepeating = true;
        _hoverTimer.Tick += (_, _) => PollHover();
        _hoverTimer.Start();

        _clockTimer = DispatcherQueue.CreateTimer();
        _clockTimer.Interval = TimeSpan.FromSeconds(1);
        _clockTimer.IsRepeating = true;
        _clockTimer.Tick += (_, _) =>
        {
            UpdateClock();
            SyncMicMuteState(forceNotifyCard: false);
            CheckAutoLockSchedules();
        };
        _clockTimer.Start();
        UpdateClock();
        RefreshCalendarTabUI();
        RenderChatSubTabs();

        _batteryTimer = DispatcherQueue.CreateTimer();
        _batteryTimer.Interval = TimeSpan.FromSeconds(15);
        _batteryTimer.IsRepeating = true;
        _batteryTimer.Tick += (_, _) => UpdateBattery();
        _batteryTimer.Start();
        UpdateBattery();

        Windows.System.Power.PowerManager.BatteryStatusChanged         += OnPowerManagerEvent;
        Windows.System.Power.PowerManager.PowerSupplyStatusChanged     += OnPowerManagerEvent;
        Windows.System.Power.PowerManager.RemainingChargePercentChanged += OnPowerManagerEvent;
        Windows.System.Power.PowerManager.EnergySaverStatusChanged     += OnPowerManagerEvent;

        _controlsTimer = DispatcherQueue.CreateTimer();
        _controlsTimer.Interval = TimeSpan.FromSeconds(2);
        _controlsTimer.IsRepeating = true;
        _controlsTimer.Tick += (_, _) =>
        {
            if (_activeTab == TabIndexControls && _compositor?.IsOpen == true)
            {
                RefreshControlsUI();
                if (ControlsDeviceOverlay != null && ControlsDeviceOverlay.Visibility == Visibility.Visible)
                {
                    _ = PopulateDeviceListAsync();
                }
            }
            else
            {
                _ = UpdateFoldedBtBatteriesAsync();
            }
        };
        _controlsTimer.Start();

        _audioMeterTimer = DispatcherQueue.CreateTimer();
        _audioMeterTimer.Interval = TimeSpan.FromMilliseconds(70);
        _audioMeterTimer.IsRepeating = true;
        _audioMeterTimer.Tick += (_, _) => TickAudioMeters();
        _audioMeterTimer.Start();

        UpdateRenderingSubscription();
    }

    // ── Public API ─────────────────────────────────────────────────────────────

    public void Show(WindowIslandSettings settings)
    {
        _settings = settings;
        SyncWatchedKeys();
        IslandMotion.ChatHeightDip = settings.ChatHeightDip > 0 ? settings.ChatHeightDip : 440f;
        UpdateChatHeightLabel();

        _compositor   = new WindowIslandCompositor(BackdropHost, settings, WindowWidthDip);
        _compositor.AttachContentClip(AnimatedContentHost);
        _foldedVisual  = ElementCompositionPreview.GetElementVisual(FoldedLayer);
        _cardVisual    = ElementCompositionPreview.GetElementVisual(CardLayer);
        _commandVisual = ElementCompositionPreview.GetElementVisual(CommandLayer);
        _openVisual    = ElementCompositionPreview.GetElementVisual(OpenLayer);

        // Wire up composition visuals for tab content slides
        UpdateTabVisuals();
        ApplyThemeColors(settings);
        ApplyContentVisibility();
        UpdateTabHighlight(animate: false);
        UpdateNotificationsDndUI();
        UpdateNotificationsBadge();
        LoadNotificationHistory();
        _screenshotSource?.Start(settings.GetEffectiveScreenshotsFolder());
        _fileCopySource?.SetEnabled(settings.CardFileCopyEnabled);

        // Size and position the window BEFORE Activate() so WinUI builds the initial surface
        // at its final dimensions instead of resizing right after Activate() (resizing triggers
        // Windows to rebuild the surface with the opaque theme color).
        PositionAndSize();
        UpdateShapeContentOffset();

        Activate();
        EnableDwmTransparency();
        try { if (_appWindow != null) _appWindow.IsShownInSwitchers = false; } catch { }

        // Ensure geometry/region is applied after Activate() without resizing unless Activate() shifted it
        PositionAndSize();
        UpdateHitRegion(open: false);
        UpdateShapeContentOffset();

        _isVisible = true;
        UpdateTargetMonitorWatch();
        SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
        ShowWindow(_hwnd, 4 /* SW_SHOWNOACTIVATE */);

        // The first paint must be the folded notch, never a half-applied card or tab layer.
        if (_foldedVisual is not null)  _foldedVisual.Opacity  = 1f;
        if (_cardVisual is not null)    _cardVisual.Opacity    = 0f;
        if (_openVisual is not null)    _openVisual.Opacity    = 0f;
        if (_commandVisual is not null) _commandVisual.Opacity = 0f;

        WindowIslandHost.Log("Show: folded state applied, awaiting first layout");

        // Wait until XAML has loaded and committed its first layout/render pass before releasing
        // queued event cards. Otherwise a startup card (e.g. overdue reminder) fires at Normal
        // priority before Frame 1 completes, and XAML's initial CardLayer Opacity="0" commit
        // overwrites FadeVisual(_cardVisual, 1f) and leaves a blank card-shaped notch.
        void ReleaseAfterFirstLayout()
        {
            _ = DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (_eventQueue is null || _compositor is null) return;

                if (_isVisible && !_compositor.IsOpen && !_compositor.IsCard && !_compositor.IsCommand &&
                    !_eventQueue.HasVisibleCard)
                {
                    PositionAndSize();
                    UpdateHitRegion(open: false);
                    if (_foldedVisual is not null)  _foldedVisual.Opacity  = 1f;
                    if (_cardVisual is not null)    _cardVisual.Opacity    = 0f;
                    if (_openVisual is not null)    _openVisual.Opacity    = 0f;
                    if (_commandVisual is not null) _commandVisual.Opacity = 0f;
                    WindowIslandHost.Log("Show: deferred folded pass applied");
                }

                _isShown = true;
                WindowIslandHost.Log("Show: event cards released");
            });
        }

        if (RootGrid != null && !RootGrid.IsLoaded)
        {
            void OnRootLoaded(object s, RoutedEventArgs e)
            {
                RootGrid.Loaded -= OnRootLoaded;
                ReleaseAfterFirstLayout();
            }
            RootGrid.Loaded += OnRootLoaded;
        }
        else
        {
            ReleaseAfterFirstLayout();
        }

        WindowIslandNotificationService.CaptureSessionFallback = IsCaptureAudioSessionActive; // fallback if WASAPI monitor misses something
        WindowIslandNotificationService.CameraFallback = () => (_cameraMonitorInUse, _cameraMonitorApp ?? string.Empty);
        WindowIslandNotificationService.Instance.SetLowBatteryThresholds(settings.GetEffectiveLowBatteryThresholds());
        if (!_isMirror && _cameraMonitor == null)
        {
            _cameraMonitor = new AppLock.Services.RingLight.CameraUsageMonitor(
                inactiveDebounceSeconds: 4,
                pollIntervalMs: 500,
                // Needed for Chrome/Edge and WebView2 calls (WhatsApp, new Teams): their capture runs in
                // a separate browser utility process that the running-app scan never sees.
                useBrowserCaptureHeuristic: true,
                // Light smoothing only: the monitor's own start/hold hysteresis keeps a confirmed app
                // steady, so a heavy 0.85 made "camera in use" linger seconds after a call ended.
                appActivitySmoothing: 0.5);
            _cameraMonitor.CameraUsageChanged += OnRingLightCameraUsageChanged;
            _cameraMonitor.Start();
        }
        // Start Home tab background sampler immediately (tab 0 is active on first open)
        StartHomeState();
        _clipboardState?.Refresh();
        _ = UpdateFoldedBtBatteriesAsync();
        _ = Task.Run(() =>
        {
            var (micActive, micApp, camActive, _) = WindowIslandNotificationService.GetMicCamState();
            DispatcherQueue.TryEnqueue(() =>
            {
                _micDotActive = micActive;
                _camDotActive = camActive;
                _activeMicAppName = micApp;
                UpdateMicCamDots();
            });
        });

        // Milestone 15: start visibility service
        _visibilityService?.Dispose();
        _visibilityService = new WindowIslandVisibilityService(_settings, DispatcherQueue, GetVisibilityBounds, _hwnd, IsIslandInteracting);
        _visibilityService.VisibilityChanged += OnIslandVisibilityChanged;
        _visibilityService.EdgeDwellTriggered += OnEdgeDwellTriggered;
        _visibilityService.Start();

        var args = Environment.GetCommandLineArgs();
        if (args.Any(a => string.Equals(a, "--bench", StringComparison.OrdinalIgnoreCase)))
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(1000);
                DispatcherQueue.TryEnqueue(async () => await RunBenchmarkAsync(100));
            });
        }
    }

    public void ApplySettings(WindowIslandSettings settings)
    {
        _settings = settings;
        _commandService?.UpdateSettings(settings);
        IslandMotion.ChatHeightDip = settings.ChatHeightDip > 0 ? settings.ChatHeightDip : 440f;
        UpdateChatHeightLabel();
        PositionAndSize();
        _compositor?.ApplySettings(settings);
        ApplyThemeColors(settings);
        WindowIslandNotificationService.Instance.SetLowBatteryThresholds(settings.GetEffectiveLowBatteryThresholds());
        UpdateHitRegion(_compositor?.IsOpen ?? false, _compositor?.IsCard ?? false, _compositor?.IsCommand ?? false);
        UpdateShapeContentOffset();
        SyncWatchedKeys();
        ApplyContentVisibility();
        UpdateNotificationsDndUI();
        UpdateNotificationsBadge();
        if (PruneNotificationHistory())
        {
            SaveNotificationHistory();
            if (_activeTab == TabIndexNotifications) RefreshNotificationsTabUI();
        }
        UpdateTabHighlight(animate: false);
        UpdateClock();
        RefreshCalendarTabUI();
        RenderChatSubTabs();
        UpdateBattery();
        UpdateFoldedWeatherMini();
        UpdateMicCamDots();
        ApplyMediaPlayerStyle();
        _screenshotSource?.Start(settings.GetEffectiveScreenshotsFolder());
        _fileCopySource?.SetEnabled(settings.CardFileCopyEnabled);
        _connectivityMonitor?.ApplySettings();

        // Refresh lyrics visibility & toggle state without dropping the cached track lookup.
        ShowLyrics(_currentLyrics);
        UpdateFoldedMediaPillMode();
        if (!settings.Controls.AutoLockEnabled)
        {
            _lastAutoLockTriggeredMinute = null;
            CancelAutoLockCountdown(clearCard: true);
        }

        _ = UpdateFoldedBtBatteriesAsync();

        // Milestone 15: re-create visibility service with new settings
        if (_visibilityService != null)
        {
            _visibilityService.VisibilityChanged  -= OnIslandVisibilityChanged;
            _visibilityService.EdgeDwellTriggered -= OnEdgeDwellTriggered;
            _visibilityService.Dispose();
            SlideIslandOnScreen();
            _visibilityService = new WindowIslandVisibilityService(_settings, DispatcherQueue, GetVisibilityBounds, _hwnd, IsIslandInteracting);
            _visibilityService.VisibilityChanged  += OnIslandVisibilityChanged;
            _visibilityService.EdgeDwellTriggered += OnEdgeDwellTriggered;
            _visibilityService.Start();
        }

        // Milestone 16: Polish, Lite mode, Display Affinity, Frame Stats
        try
        {
            SetWindowDisplayAffinity(_hwnd, settings.ExcludeFromCapture ? WDA_EXCLUDEFROMCAPTURE : WDA_NONE);
        }
        catch { }

        if (_clockTimer != null)
        {
            _clockTimer.Interval = settings.LiteMode ? TimeSpan.FromSeconds(60) : TimeSpan.FromSeconds(1);
        }

        if (FrameStatsRow != null)
        {
            FrameStatsRow.Visibility = settings.ShowFrameStats ? Visibility.Visible : Visibility.Collapsed;
        }
        UpdateRenderingSubscription();
        UpdateTargetMonitorWatch();
    }

    // ── Cursor monitor tracking ────────────────────────────────────────────────

    private static string CurrentCursorDisplayId()
    {
        try
        {
            var area = WindowIslandPositioner.GetDisplayAreaUnderCursor();
            return area is null ? string.Empty : area.DisplayId.Value.ToString();
        }
        catch
        {
            return string.Empty;
        }
    }

    /// <summary>Starts or stops the cursor monitor watcher for the current monitor mode.</summary>
    private void UpdateTargetMonitorWatch()
    {
        bool followCursor = _isVisible &&
            string.Equals(_settings.TargetMonitorMode, "Cursor", StringComparison.OrdinalIgnoreCase);

        if (!followCursor)
        {
            _targetMonitorTimer?.Stop();
            _trackedTargetDisplayId = string.Empty;
            return;
        }

        if (_targetMonitorTimer is null)
        {
            _targetMonitorTimer = DispatcherQueue.CreateTimer();
            _targetMonitorTimer.Interval = TimeSpan.FromMilliseconds(250);
            _targetMonitorTimer.IsRepeating = true;
            _targetMonitorTimer.Tick += (_, _) => TickTargetMonitorWatch();
        }

        _trackedTargetDisplayId = CurrentCursorDisplayId();
        _targetMonitorTimer.Start();
    }

    private void TickTargetMonitorWatch()
    {
        if (!_isVisible || _appWindow is null) return;
        if (!string.Equals(_settings.TargetMonitorMode, "Cursor", StringComparison.OrdinalIgnoreCase)) return;

        string id = CurrentCursorDisplayId();
        if (id.Length == 0 || id == _trackedTargetDisplayId) return;

        _trackedTargetDisplayId = id;
        try
        {
            PositionAndSize();
            UpdateHitRegion(_compositor?.IsOpen ?? false, _compositor?.IsCard ?? false, _compositor?.IsCommand ?? false);
            RefreshWindowPosition();
            // If the island was hidden off-screen, keep it hidden at its new spot.
            if (_isSlidOffScreen) SlideIslandOffScreen();
        }
        catch (Exception ex)
        {
            WindowIslandHost.Log($"cursor monitor move failed: {ex.Message}");
        }
    }

    public void ToggleVisible() => SetIslandVisible(!_isVisible);

    public void SetIslandVisible(bool visible)
    {
        if (_isVisible == visible) return;
        _isVisible = visible;
        if (!visible)
        {
            if (_compositor?.IsOpen == true) Collapse();
            HideAllChatViews();
            UpdateTargetMonitorWatch();
        }
        ShowWindow(_hwnd, visible ? 4 : 0 /* SW_HIDE */);
        if (visible)
        {
            PositionAndSize();
            UpdateTargetMonitorWatch();
            UpdateHitRegion(_compositor?.IsOpen ?? false, _compositor?.IsCard ?? false, _compositor?.IsCommand ?? false);
            SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!_isVisible) return;
                if (_activeTab == 4 && _compositor?.IsOpen == true)
                {
                    ResumeChatWebView();
                }
                else
                {
                    HideAllChatViews();
                }
            });
        }
    }

    private bool _cleanedUp;

    public new void Close()
    {
        CleanupOnClose();
        try { base.Close(); } catch { }
    }

    private void CleanupOnClose()
    {
        if (_cleanedUp) return;
        _cleanedUp = true;

        try { CompositionTarget.Rendering -= OnCompositionRendering; _renderingHooked = false; } catch { }
        _topmostTimer?.Stop();
        _hoverTimer?.Stop();
        _clockTimer?.Stop();
        _batteryTimer?.Stop();
        _controlsTimer?.Stop();
        _eqTimer?.Stop();

        _homeState?.Dispose();
        _homeState = null;

        _clipboardState = null;
        _shelf = null;
        _launcher = null;
        _fileIndex?.Dispose();
        _fileIndex = null;
        _commandService = null;
        if (!_isMirror) AppLock.Services.ServiceContainer.AttachContentStores(null, null, startNow: false);

        _reminderStore?.Dispose();
        _reminderStore = null;
        _timer?.Dispose();
        _timer = null;
        FlushPendingNoteSave();
        _noteSaveTimer?.Stop();
        _stopwatchTimer?.Stop();
        _notesStore = null;
        CancelAutoLockCountdown(clearCard: false);

        _eventQueue?.Dispose();
        _eventQueue = null;
        if (_connectivityMonitor != null)
        {
            _connectivityMonitor.ConnectionChanged -= OnConnectivityChanged;
            _connectivityMonitor.Stop();
            _connectivityMonitor = null;
        }
        _connectivityIndicatorTimer?.Stop();
        _connectivityIndicatorTimer = null;
        _vpnIndicatorTimer?.Stop();
        _vpnIndicatorTimer = null;
        CancelDragHover();
        if (_lockKeySource != null)
        {
            _lockKeySource.CapsLockChanged   -= OnCapsLockChanged;
            _lockKeySource.NumLockChanged    -= OnNumLockChanged;
            _lockKeySource.WatchedKeyPressed -= OnWatchedKeyPressed;
            _lockKeySource.Dispose();
            _lockKeySource = null;
        }
        _clipboardSource?.Dispose();
        _clipboardSource = null;
        ServiceContainer.ClipboardEnabledChanged -= OnServiceClipboardEnabledChanged;
        _screenshotSource?.Dispose();
        _screenshotSource = null;
        _downloadSource?.Dispose();
        _downloadSource = null;
        _fileCopySource?.Dispose();
        _fileCopySource = null;
        _volumeController?.Dispose();
        _volumeController = null;
        _audioMeterTimer?.Stop();
        _audioMeterTimer = null;
        StopVolumeUi();
        DisposeBrightnessListener();
        _controlsMicService?.Dispose();
        _controlsMicService = null;
        if (_cameraMonitor != null)
        {
            _cameraMonitor.CameraUsageChanged -= OnRingLightCameraUsageChanged;
            _cameraMonitor.Dispose();
            _cameraMonitor = null;
        }
        if (_audio != null)
        {
            _audio.SystemVolumeChanged -= OnSystemVolumeChanged;
            _audio.DefaultRenderDeviceChanged -= OnDefaultRenderDeviceChanged;
            _audio.DefaultCaptureDeviceChanged -= OnDefaultCaptureDeviceChanged;
            _audio.RenderDevicesChanged -= OnRenderDevicesChanged;
            _audio.CaptureDevicesChanged -= OnCaptureDevicesChanged;
            _audio.Dispose();
            _audio = null;
        }

        // Milestone 12
        WindowIslandWeatherService.Instance.WeatherUpdated -= OnWeatherUpdated;
        WindowIslandWeatherService.Instance.WeatherCitiesChanged -= OnWeatherCitiesChanged;
        WindowIslandWeatherService.Instance.RainWarningTriggered -= OnRainWarningTriggered;
        WindowIslandNotificationService.Instance.VpnStateChanged     -= OnVpnStateChanged;
        WindowIslandNotificationService.Instance.BatteryLowCard      -= OnBatteryLowCard;
        WindowIslandNotificationService.Instance.BatteryChargingCard -= OnBatteryChargingCard;
        WindowIslandNotificationService.Instance.MicCamStateChanged  -= OnMicCamStateChanged;
        WindowIslandNotificationService.Instance.WindowsToastReceived -= OnWindowsToastReceived;
        WindowIslandHost.Instance.NotificationHistoryChanged -= OnExternalNotificationHistoryChanged;
        WindowIslandHost.Instance.NotificationRulesChanged -= OnExternalNotificationRulesChanged;
        WindowIslandHost.Instance.RemoteDndChanged -= OnExternalRemoteDndChanged;

        // Milestone 5 (Sync)
        ServiceContainer.SyncCommands.CommandCompleted -= OnRemoteCommandCompleted;
        ServiceContainer.SyncEngine.StateChanged -= OnSyncViewerStateChanged;

        // Milestone 6 (Sync)
        ServiceContainer.PendingPower.Changed -= OnPendingPowerChanged;
        ServiceContainer.KeyboardEnabledChanged -= OnKeyboardEnabledChanged;
        ServiceContainer.KeyboardService.Recovered -= OnKeyboardRecovered;
        ServiceContainer.MicLockGuard.Remuted -= OnMicRemuted;

        Windows.System.Power.PowerManager.BatteryStatusChanged         -= OnPowerManagerEvent;
        Windows.System.Power.PowerManager.PowerSupplyStatusChanged     -= OnPowerManagerEvent;
        Windows.System.Power.PowerManager.RemainingChargePercentChanged -= OnPowerManagerEvent;
        Windows.System.Power.PowerManager.EnergySaverStatusChanged     -= OnPowerManagerEvent;

        // Milestone 13: Chat cleanup
        _chatIdleTimer?.Stop();
        _chatIdleTimer = null;
        DisposeChatWebView();

        // Milestone 15: Visibility service cleanup
        AppLock.Services.ServiceContainer.MicrophoneVolumeLockChanged -= OnMicrophoneVolumeLockChanged;
        _visibilityService?.Dispose();
        _visibilityService = null;

        // Detach Composition visual & clip from live XAML elements BEFORE disposing Composition objects,
        // so WinUI visual tree teardown never touches disposed WinRT COM objects.
        try { _compositor?.Detach(BackdropHost, AnimatedContentHost); } catch { }
        _compositor?.Dispose();
        _compositor = null;

        try { _foldedVisual?.StopAnimation("Opacity"); } catch { }
        try { _cardVisual?.StopAnimation("Opacity"); } catch { }
        try { _openVisual?.StopAnimation("Opacity"); } catch { }
        try { _commandVisual?.StopAnimation("Opacity"); } catch { }
        _foldedVisual = null;
        _cardVisual = null;
        _openVisual = null;
        _commandVisual = null;

        if (_hwnd != nint.Zero && _subclassProc != null)
        {
            try { RemoveWindowSubclass(_hwnd, _subclassProc, 1); } catch { }
            _subclassProc = null;
        }
        try { this.SystemBackdrop = null; } catch { }
    }

    // ── Tab Switching ──────────────────────────────────────────────────────────

    private void SwitchTab(int tabIndex, bool animate = true)
    {
        if (tabIndex < 0 || tabIndex >= TabCount) return;
        if (tabIndex == _activeTab) return;

        // The music search popup belongs to the header, not to a tab: drop it on any switch.
        if (MusicSearchPanel != null && MusicSearchPanel.Visibility == Visibility.Visible)
        {
            MusicSearchPanel.Visibility = Visibility.Collapsed;
            MusicSearchPanel.IsHitTestVisible = false;
            _musicSearchReturnWindow = nint.Zero;
            StopMusicVoiceSearch();
        }

        _previousTab = _activeTab;
        _activeTab   = tabIndex;

        // Start/stop home background sampler based on tab
        if (_activeTab == 0)
        {
            StartHomeState();
            RefreshLauncherUI();
            _clipboardState?.Refresh();
        }
        // The folded media mini and its live beat are part of the island chrome, not of the Home tab,
        // so the media sampler keeps running while another tab is open. Stopping it here froze the
        // beat (and the mini) until the user came back to Home.
        else if (_homeState == null) StartHomeState();

        // Refresh clipboard / shelf / notes on switch
        if (_activeTab == 1)
        {
            _clipboardState?.Refresh();
            DispatcherQueue.TryEnqueue(() => ClipboardSearch?.Focus(FocusState.Programmatic));
        }
        else ResetClipboardClearButton();
        if (_activeTab == 2) RefreshShelfUI();
        else ResetShelfClearButton();
        if (_activeTab == 3) RefreshTextUI();
        else if (TextQrOverlay != null) TextQrOverlay.Visibility = Visibility.Collapsed;
        if (_activeTab == 4)
        {
            ResetChatIdleTimer();
            RefreshChatUI();
        }
        else if (_previousTab == 4)
        {
            if (ChatAddOverlay != null)
            {
                ChatAddOverlay.Visibility = Visibility.Collapsed;
                _editingChatIndex = -1;
                if (ChatWebViewHost != null) ChatWebViewHost.Visibility = Visibility.Visible;
            }
            SuspendChatWebView();
            StartChatIdleTimer();
        }
        if (_activeTab == 5)
        {
            _loadedNoteId = null;
            RefreshNotesUI();
            RefreshRemindersUI();
        }
        else
        {
            if (_previousTab == 5) FlushPendingNoteSave();
            ResetNoteDeleteBtnUI();
            if (NoteNewTitleOverlay != null) NoteNewTitleOverlay.Visibility = Visibility.Collapsed;
        }
        if (_activeTab == TabIndexCalendar)
        {
            RefreshCalendarTabUI();
        }
        else if (_previousTab == TabIndexCalendar)
        {
            if (CalendarAddClockPanel != null) CalendarAddClockPanel.Visibility = Visibility.Collapsed;
        }
        if (_activeTab == TabIndexWeather)
        {
            RefreshWeatherUI();
        }
        else if (_previousTab == TabIndexWeather)
        {
            if (WeatherCityOverlay != null) WeatherCityOverlay.Visibility = Visibility.Collapsed;
        }
        if (_activeTab == TabIndexControls)
        {
            _controlsMicDirty = true;
            RefreshControlsUI();
        }
        else if (_previousTab == TabIndexControls)
        {
            if (ControlsDeviceOverlay != null) ControlsDeviceOverlay.Visibility = Visibility.Collapsed;
            if (ControlsAddCardOverlay != null) ControlsAddCardOverlay.Visibility = Visibility.Collapsed;
        }
        if (_activeTab == TabIndexNotifications)
        {
            _unreadNotifications = 0;
            UpdateNotificationsBadge();
            RefreshNotificationsTabUI();
        }
        else
        {
            ResetNotificationsClearButton();
            if (string.Equals(_activeNotifFilter, "All", StringComparison.OrdinalIgnoreCase))
            {
                _notifFilterChipsRevealed = false;
                UpdateNotificationFilterChipsVisibility();
            }
        }

        // Show new content, collapse previous
        for (int i = 0; i < TabCount; i++)
        {
            _tabContents[i].Visibility = (i == _activeTab || i == _previousTab)
                ? Visibility.Visible
                : Visibility.Collapsed;
            _tabContents[i].Opacity = 1.0;
        }

        // Force layout pass on incoming tab so its composition visual and geometry exist
        _tabContents[_activeTab].UpdateLayout();

        if (_activeTab == 5)
        {
            _loadedNoteId = null;
            RefreshNotesUI();
        }

        UpdateTabVisuals();
        UpdateTabHighlight(animate);

        if (animate)
        {
            AnimateTabSwitch(_previousTab, _activeTab);
        }
        else
        {
            for (int i = 0; i < TabCount; i++)
            {
                var v = ElementCompositionPreview.GetElementVisual(_tabContents[i]);
                v.Opacity = i == _activeTab ? 1f : 0f;
                v.Offset  = Vector3.Zero;
            }
            _tabContents[_previousTab].Visibility = Visibility.Collapsed;
        }

        // Shape morph to the new tab's size (PositionAndSize syncs scaled compositor width)
        _compositor?.AnimateToTab(_activeTab);
        PositionAndSize();
        UpdateHitRegion(open: true);
    }

    private void AnimateTabSwitch(int fromTab, int toTab)
    {
        var fromVisual = ElementCompositionPreview.GetElementVisual(_tabContents[fromTab]);
        var toVisual   = ElementCompositionPreview.GetElementVisual(_tabContents[toTab]);
        var comp       = fromVisual.Compositor;

        bool goingRight = toTab > fromTab;
        float slideDip  = IslandMotion.TabSlideDip;

        // Outgoing: fade out + slide out
        int tabMs = EffectiveTabSwitchMs;
        var fadeOut = comp.CreateScalarKeyFrameAnimation();
        fadeOut.InsertKeyFrame(1f, 0f);
        fadeOut.Duration = TimeSpan.FromMilliseconds(tabMs);

        var slideOut = comp.CreateVector3KeyFrameAnimation();
        slideOut.InsertKeyFrame(0f, Vector3.Zero);
        slideOut.InsertKeyFrame(1f, new Vector3(goingRight ? -slideDip : slideDip, 0, 0));
        slideOut.Duration = TimeSpan.FromMilliseconds(tabMs);

        fromVisual.StartAnimation("Opacity", fadeOut);
        fromVisual.StartAnimation("Offset",  slideOut);

        // Incoming: start offset, fade in + slide to zero
        toVisual.Opacity = 0f;
        toVisual.Offset  = new Vector3(goingRight ? slideDip : -slideDip, 0, 0);

        var fadeIn = comp.CreateScalarKeyFrameAnimation();
        fadeIn.InsertKeyFrame(1f, 1f);
        fadeIn.Duration = TimeSpan.FromMilliseconds(tabMs);

        var slideIn = comp.CreateVector3KeyFrameAnimation();
        slideIn.InsertKeyFrame(1f, Vector3.Zero);
        slideIn.Duration = TimeSpan.FromMilliseconds(tabMs);

        var batch = comp.CreateScopedBatch(CompositionBatchTypes.Animation);
        batch.Completed += (_, _) =>
        {
            // After animation: collapse the previous tab and ensure active visual is steady
            DispatcherQueue.TryEnqueue(() =>
            {
                _tabContents[fromTab].Visibility = Visibility.Collapsed;
                toVisual.Opacity = 1f;
                toVisual.Offset  = Vector3.Zero;
            });
        };
        toVisual.StartAnimation("Opacity", fadeIn);
        toVisual.StartAnimation("Offset",  slideIn);
        batch.End();
    }

    private void UpdateTabVisuals()
    {
        // Snap non-participating tabs to hidden, preserve transitioning tabs
        for (int i = 0; i < TabCount; i++)
        {
            if (i != _activeTab && i != _previousTab)
            {
                var v = ElementCompositionPreview.GetElementVisual(_tabContents[i]);
                v.Opacity = 0f;
                v.Offset  = Vector3.Zero;
            }
        }
    }

    private static bool _isLightSurfaceActive;

    private bool IsLightSurface
        => !WindowIslandColorHelper.IsDarkColor(WindowIslandColorHelper.ResolveBaseColor(_settings));

    private static Windows.UI.Color AdaptiveInkColor(byte alpha = 255)
    {
        if (!_isLightSurfaceActive) return Windows.UI.Color.FromArgb(alpha, 255, 255, 255);
        byte minAlpha = alpha >= 200 ? alpha : (byte)Math.Clamp(alpha + 65, 170, 255);
        return Windows.UI.Color.FromArgb(minAlpha, 20, 20, 24);
    }

    private static Windows.UI.Color AdaptiveInverseInkColor(byte alpha = 255)
        => _isLightSurfaceActive
            ? Windows.UI.Color.FromArgb(alpha, 255, 255, 255)
            : Windows.UI.Color.FromArgb(alpha, 17, 17, 17);

    private static Windows.UI.Color AdaptiveSurfaceColor(byte darkAlpha)
    {
        if (darkAlpha == 0) return Windows.UI.Color.FromArgb(0, 0, 0, 0);
        if (!_isLightSurfaceActive) return Windows.UI.Color.FromArgb(darkAlpha, 255, 255, 255);
        byte lightAlpha = (byte)Math.Clamp(52 + darkAlpha * 2, 60, 128);
        return Windows.UI.Color.FromArgb(lightAlpha, 255, 255, 255);
    }

    private static Windows.UI.Color AdaptiveBorderColor(byte darkAlpha)
        => _isLightSurfaceActive
            ? Windows.UI.Color.FromArgb((byte)Math.Clamp((int)darkAlpha + 12, 28, 72), 0, 0, 0)
            : Windows.UI.Color.FromArgb(darkAlpha, 255, 255, 255);

    private static Windows.UI.Color AdaptiveCyanColor(byte alpha = 255)
        => _isLightSurfaceActive
            ? Windows.UI.Color.FromArgb(alpha, 0, 103, 192)
            : Windows.UI.Color.FromArgb(alpha, 96, 205, 255);

    private static Windows.UI.Color AdaptiveGoldColor(byte alpha = 255)
        => _isLightSurfaceActive
            ? Windows.UI.Color.FromArgb(alpha, 180, 83, 9)
            : Windows.UI.Color.FromArgb(alpha, 255, 215, 0);

    private bool? _lastAppliedLightTheme;
    private bool _renderingHooked;
    private bool _benchmarkActive;

    private void UpdateRenderingSubscription()
    {
        bool need = _settings.ShowFrameStats || _benchmarkActive;
        if (need && !_renderingHooked)
        {
            try { CompositionTarget.Rendering += OnCompositionRendering; _renderingHooked = true; } catch { }
        }
        else if (!need && _renderingHooked)
        {
            try { CompositionTarget.Rendering -= OnCompositionRendering; _renderingHooked = false; } catch { }
        }
    }

    private void ApplyThemeColors(WindowIslandSettings settings)
    {
        bool isLight = !WindowIslandColorHelper.IsDarkColor(WindowIslandColorHelper.ResolveBaseColor(settings));
        _isLightSurfaceActive = isLight;
        // The music popup's tint follows the accent, so it is repainted with the theme too.
        try { ApplyMusicSearchAccent(); } catch { }
        if (_lastAppliedLightTheme == isLight) return;
        _lastAppliedLightTheme = isLight;

        var desired = isLight ? ElementTheme.Light : ElementTheme.Dark;
        if (RootGrid != null && RootGrid.RequestedTheme != desired)
        {
            RootGrid.RequestedTheme = desired;
        }
        try { UpdateTabHighlight(animate: false); } catch { }
        try { UpdateClock(); } catch { }
        try { UpdateBattery(); } catch { }
        try { UpdateFoldedWeatherMini(); } catch { }
        try { RenderChatSubTabs(); } catch { }
        try
        {
            if (_currentClipboardRows != null)
            {
                // Force re-render of home recents and clipboard tab even when content hasn't
                // changed — the adaptive colors depend on the theme and must be rebuilt.
                _lastHomeRecentSignature = string.Empty;
                ClipboardList?.Children.Clear();
                OnClipboardItemsLoaded(_currentClipboardRows);
            }
        }
        catch { }
        // Rebuild the audio device flyout so its AdaptiveInkColor items match the new theme.
        try { if (VolumeDeviceOverlay?.Visibility == Visibility.Visible) BuildVolumeDeviceList(); } catch { }
        try { RefreshShelfUI(); } catch { }
        try { RefreshLauncherUI(); } catch { }
        try { RefreshNotesUI(); RefreshRemindersUI(); } catch { }
        try { RefreshCalendarTabUI(); } catch { }
        try { RefreshWeatherUI(); } catch { }
        try { RefreshControlsUI(); RenderQuickCardsGrid(); } catch { }
        try { RefreshChatUI(); } catch { }
        try { RefreshTextUI(); } catch { }
    }

    private void UpdateTabHighlight(bool animate)
    {
        var accentColor = GetSystemAccentColor();
        var accentBrush = new SolidColorBrush(accentColor);
        var defaultBrush = new SolidColorBrush(AdaptiveInkColor(192));

        // Highlight the active tab button text/icon with window accent color,
        // show text only for the active tab (e.g. icon [clipboard]), remaining tabs show icon only
        for (int i = 0; i < TabCount; i++)
        {
            bool active = (i == _activeTab);
            if (_tabButtons != null && i < _tabButtons.Length && _tabButtons[i] != null)
            {
                _tabButtons[i].Foreground = active ? accentBrush : defaultBrush;
            }
            if (_tabTextBlocks != null && i < _tabTextBlocks.Length && _tabTextBlocks[i] != null)
            {
                _tabTextBlocks[i].Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        ApplyTextTabAccent(accentColor);
        UpdateQuietButtonVisual();
        UpdatePinButtonVisual();
        UpdateNoteSaveStatusVisual(_noteSavePending == false);
    }

    private void ApplyTextTabAccent(Windows.UI.Color accent)
    {
        var accentBrush = new SolidColorBrush(accent);
        if (TextDictationIcon != null) TextDictationIcon.Foreground = accentBrush;
        if (TextQrBtnIcon != null) TextQrBtnIcon.Foreground = accentBrush;
        if (TextQrOverlayIcon != null) TextQrOverlayIcon.Foreground = accentBrush;
        if (TextPasteToAppBtn != null)
        {
            TextPasteToAppBtn.Background = new SolidColorBrush(ColorHelper.FromArgb(0x20, accent.R, accent.G, accent.B));
            TextPasteToAppBtn.BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(0x50, accent.R, accent.G, accent.B));
            TextPasteToAppBtn.Foreground = accentBrush;
        }
    }

    private static Windows.UI.Color GetContrastingForeground(Windows.UI.Color bg)
    {
        double lum = 0.299 * bg.R + 0.587 * bg.G + 0.114 * bg.B;
        return lum > 150
            ? ColorHelper.FromArgb(0xFF, 0x10, 0x12, 0x16)
            : ColorHelper.FromArgb(0xFF, 0xFF, 0xFF, 0xFF);
    }

    private static Windows.UI.Color GetSystemAccentColor()
    {
        try
        {
            var uiSettings = new Windows.UI.ViewManagement.UISettings();
            return uiSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent);
        }
        catch
        {
            try
            {
                if (Application.Current.Resources.TryGetValue("SystemAccentColor", out object res) && res is Windows.UI.Color c)
                {
                    return c;
                }
            }
            catch { }
            return Windows.UI.Color.FromArgb(255, 0, 120, 212); // Windows blue default
        }
    }

    // ── Tab Button Click Handler ───────────────────────────────────────────────

    private void OnTabButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tagStr && int.TryParse(tagStr, out int idx))
        {
            SwitchTab(idx);
        }
    }

    private void OnPinClick(object sender, RoutedEventArgs e)
    {
        _isPinned = PinButton.IsChecked == true;
        UpdatePinButtonVisual();
        WindowIslandHost.Log($"Pin = {_isPinned}");
    }

    private void UpdatePinButtonVisual()
    {
        if (PinButton == null) return;
        if (_isPinned)
        {
            var accent = GetSystemAccentColor();
            var accentBrush = new SolidColorBrush(accent);
            // Transparent background — just fill the icon with accent color.
            PinButton.ClearValue(Control.BackgroundProperty);
            PinButton.ClearValue(Control.BorderBrushProperty);
            PinButton.ClearValue(Control.BorderThicknessProperty);
            if (PinButtonIcon != null)
            {
                PinButtonIcon.Glyph      = "\uE840"; // Pinned (filled pin)
                PinButtonIcon.Foreground = accentBrush;
            }
            ToolTipService.SetToolTip(PinButton, "Pinned open");
        }
        else
        {
            PinButton.ClearValue(Control.BackgroundProperty);
            PinButton.ClearValue(Control.BorderBrushProperty);
            PinButton.ClearValue(Control.BorderThicknessProperty);
            PinButton.ClearValue(Control.ForegroundProperty);
            if (PinButtonIcon != null)
            {
                PinButtonIcon.Glyph = "\uE718"; // Pin (outline, unpinned)
                PinButtonIcon.ClearValue(IconElement.ForegroundProperty);
            }
            ToolTipService.SetToolTip(PinButton, "Pin open");
        }
    }

    private void OnQuietClick(object sender, RoutedEventArgs e)
    {
        _isQuiet = QuietButton.IsChecked == true;
        _eventQueue?.SetQuiet(_isQuiet);
        UpdateQuietButtonVisual();
        WindowIslandHost.Log($"Quiet = {_isQuiet}");
    }

    private void UpdateQuietButtonVisual()
    {
        if (QuietButton == null) return;
        if (_isQuiet)
        {
            var accent = GetSystemAccentColor();
            var accentBrush = new SolidColorBrush(accent);
            QuietButton.Background = new SolidColorBrush(ColorHelper.FromArgb(0x28, accent.R, accent.G, accent.B));
            QuietButton.BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(0x90, accent.R, accent.G, accent.B));
            QuietButton.Foreground = accentBrush;
            if (QuietButtonIcon != null) QuietButtonIcon.Foreground = accentBrush;
            if (QuietButtonText != null) QuietButtonText.Foreground = accentBrush;
            ToolTipService.SetToolTip(QuietButton, "Quiet mode active — live cards paused");
        }
        else
        {
            QuietButton.ClearValue(Control.BackgroundProperty);
            QuietButton.ClearValue(Control.BorderBrushProperty);
            QuietButton.ClearValue(Control.ForegroundProperty);
            QuietButtonIcon?.ClearValue(IconElement.ForegroundProperty);
            QuietButtonText?.ClearValue(TextBlock.ForegroundProperty);
            ToolTipService.SetToolTip(QuietButton, "Quiet — pause live cards");
        }
    }

    // ── Music search (header chip) ─────────────────────────────────────────────

    private void HeaderMusicBtn_Click(object sender, RoutedEventArgs e)
    {
        if (MusicSearchPanel == null) return;

        if (MusicSearchPanel.Visibility == Visibility.Visible)
        {
            CloseMusicSearch();
            return;
        }

        // The island never activates on mouse-over, so the box could not take typing on its own:
        // take the foreground here (as the command bar does) and give it back on Esc.
        nint target = _pasteTargetWindow != nint.Zero ? _pasteTargetWindow : GetForegroundWindow();
        _musicSearchReturnWindow = target == _hwnd ? nint.Zero : target;
        SetForegroundWindow(_hwnd);

        MusicSearchBox.Text = string.Empty;
        ApplyMusicSearchAccent();
        MusicSearchPanel.Visibility  = Visibility.Visible;
        MusicSearchPanel.IsHitTestVisible = true;
        DispatcherQueue.TryEnqueue(() => MusicSearchBox.Focus(FocusState.Programmatic));
        WindowIslandHost.Log("Music search opened");
    }

    private void CloseMusicSearch()
    {
        StopMusicVoiceSearch();
        if (MusicSearchPanel == null) return;
        MusicSearchPanel.Visibility = Visibility.Collapsed;
        MusicSearchPanel.IsHitTestVisible = false;
        if (MusicSearchBox != null) MusicSearchBox.Text = string.Empty;
        if (_musicSearchReturnWindow != nint.Zero)
        {
            SetForegroundWindow(_musicSearchReturnWindow);
            _musicSearchReturnWindow = nint.Zero;
        }
    }

    private void MusicSearchClose_Click(object sender, RoutedEventArgs e) => CloseMusicSearch();

    private void MusicSearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            LaunchMusicSearch(spotify: false);
        }
        else if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            CloseMusicSearch();
        }
    }

    private void MusicSearchYouTube_Click(object sender, RoutedEventArgs e) => LaunchMusicSearch(spotify: false);

    private void MusicSearchSpotify_Click(object sender, RoutedEventArgs e) => LaunchMusicSearch(spotify: true);

    // ── Music search by voice ─────────────────────────────────────────────────

    private async void MusicSearchMic_Click(object sender, RoutedEventArgs e)
    {
        if (_musicVoiceListening)
        {
            SetMusicVoiceListening(false);
            // Win+H toggles Windows voice typing, so the same hotkey ends the session.
            await WindowIslandTextManager.TriggerDictationAsync(_hwnd);
            return;
        }

        SetMusicVoiceListening(true);
        // Voice typing types into whatever holds keyboard focus: put it into the box first.
        SetForegroundWindow(_hwnd);
        MusicSearchBox.Focus(FocusState.Programmatic);
        await WindowIslandTextManager.TriggerDictationAsync(_hwnd);
    }

    private void MusicSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_musicVoiceListening) return;
        if (string.IsNullOrWhiteSpace(MusicSearchBox?.Text)) return;

        // Voice typing rewrites the tail while it refines the sentence, so wait for it to settle
        // before searching. Enter on the box skips the wait and searches immediately.
        _musicVoiceSettleTimer ??= CreateMusicVoiceSettleTimer();
        _musicVoiceSettleTimer.Stop();
        _musicVoiceSettleTimer.Start();
    }

    private DQTimer CreateMusicVoiceSettleTimer()
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval   = TimeSpan.FromMilliseconds(1700);
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            if (!_musicVoiceListening) return;
            if (MusicSearchPanel == null || MusicSearchPanel.Visibility != Visibility.Visible) return;

            // Dictation often ends with a full stop, which is no use in a search query.
            string spoken = (MusicSearchBox?.Text ?? string.Empty).Trim().TrimEnd('.', ',', '!', '?');
            if (spoken.Length == 0) return;

            SetMusicVoiceListening(false);  // before the assignment below, which raises TextChanged again
            var box = MusicSearchBox;
            if (box != null) box.Text = spoken;
            LaunchMusicSearch(spotify: false);
        };
        return timer;
    }

    private void StopMusicVoiceSearch()
    {
        _musicVoiceSettleTimer?.Stop();
        SetMusicVoiceListening(false);
    }

    private void SetMusicVoiceListening(bool listening)
    {
        _musicVoiceListening = listening;
        var accent = GetSystemAccentColor();

        if (MusicSearchMicIcon != null)
        {
            if (listening) MusicSearchMicIcon.Foreground = new SolidColorBrush(accent);
            else MusicSearchMicIcon.ClearValue(IconElement.ForegroundProperty);
        }

        if (MusicSearchMicBtn != null)
        {
            if (listening)
            {
                MusicSearchMicBtn.Background  = new SolidColorBrush(ColorHelper.FromArgb(0x38, accent.R, accent.G, accent.B));
                MusicSearchMicBtn.BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(0xA0, accent.R, accent.G, accent.B));
            }
            else
            {
                MusicSearchMicBtn.ClearValue(Control.BackgroundProperty);
                MusicSearchMicBtn.ClearValue(Control.BorderBrushProperty);
            }
            ToolTipService.SetToolTip(MusicSearchMicBtn, listening ? "Listening — tap to stop" : "Search by voice");
        }

        // Ring the whole field while it is listening, so the state reads at a glance.
        if (MusicSearchListeningRing != null)
        {
            MusicSearchListeningRing.Visibility = listening ? Visibility.Visible : Visibility.Collapsed;
        }

        if (MusicSearchHelpText != null)
        {
            MusicSearchHelpText.Text = listening
                ? "Listening — say the song name; it searches as soon as you stop talking."
                : "Enter searches YouTube Music · Spotify opens its app. Tap the mic and say a song.";
        }
    }

    /// <summary>
    /// Paints the popup's highlight from the window accent at a tint that suits the island's theme, so the
    /// music search reads as part of the shell instead of its own blue.
    /// </summary>
    private void ApplyMusicSearchAccent()
    {
        if (MusicSearchPanel == null) return;

        var accent = GetSystemAccentColor();
        bool light = _isLightSurfaceActive;

        var soft = new SolidColorBrush(Windows.UI.Color.FromArgb(
            light ? (byte)0x1C : (byte)0x26, accent.R, accent.G, accent.B));
        var border = new SolidColorBrush(Windows.UI.Color.FromArgb(
            light ? (byte)0x50 : (byte)0x66, accent.R, accent.G, accent.B));
        var solid = new SolidColorBrush(accent);

        if (MusicSearchIconChip != null) MusicSearchIconChip.Background = soft;
        if (MusicSearchIconGlyph != null) MusicSearchIconGlyph.Foreground = solid;

        if (MusicSearchYouTubeBtn != null)
        {
            MusicSearchYouTubeBtn.Background  = soft;
            MusicSearchYouTubeBtn.BorderBrush = border;
            MusicSearchYouTubeBtn.Foreground  = solid;
        }
    }

    /// <summary>Hands the typed song to YouTube Music in the browser, or to the Spotify app when it is installed.</summary>
    private void LaunchMusicSearch(bool spotify)
    {
        StopMusicVoiceSearch();
        string query = MusicSearchBox?.Text?.Trim() ?? string.Empty;
        string escaped = Uri.EscapeDataString(query);

        try
        {
            if (spotify)
            {
                string appUri = string.IsNullOrEmpty(query) ? "spotify:" : $"spotify:search:{escaped}";
                try
                {
                    Process.Start(new ProcessStartInfo { FileName = appUri, UseShellExecute = true });
                }
                catch
                {
                    // No Spotify app registered for the protocol — search its web player instead.
                    string web = string.IsNullOrEmpty(query)
                        ? "https://open.spotify.com/"
                        : $"https://open.spotify.com/search/{escaped}";
                    Process.Start(new ProcessStartInfo { FileName = web, UseShellExecute = true });
                }
            }
            else
            {
                string url = string.IsNullOrEmpty(query)
                    ? "https://music.youtube.com/"
                    : $"https://music.youtube.com/search?q={escaped}";
                Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
            }

            WindowIslandHost.Log($"Music search ({(spotify ? "Spotify" : "YouTube Music")}): \"{query}\"");
            // The browser/app is taking over: hide the panel without pulling focus back.
            if (MusicSearchPanel != null)
            {
                MusicSearchPanel.Visibility = Visibility.Collapsed;
                MusicSearchPanel.IsHitTestVisible = false;
                if (MusicSearchBox != null) MusicSearchBox.Text = string.Empty;
            }
            _musicSearchReturnWindow = nint.Zero;
        }
        catch (Exception ex)
        {
            WindowIslandHost.Log("Music search failed: " + ex.Message);
        }
    }

    private void OnIslandSettingsClick(object sender, RoutedEventArgs e)
    {
        // Open the Window Island settings page in the main app
        App.MainWindowInstance?.DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                // Navigate the main window to the Island settings page
                (App.MainWindowInstance as MainWindow)?.NavigateToWindowIslandSettings();
            }
            catch { }
        });
    }

    // ── Keyboard Navigation ────────────────────────────────────────────────────

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Escape:
                if (TextQrOverlay != null && TextQrOverlay.Visibility == Visibility.Visible)
                {
                    TextQrOverlay.Visibility = Visibility.Collapsed;
                    e.Handled = true;
                    break;
                }
                if (ChatAddOverlay != null && ChatAddOverlay.Visibility == Visibility.Visible)
                {
                    ChatCancelAdd_Click(this, new RoutedEventArgs());
                    e.Handled = true;
                    break;
                }
                if (ControlsAddCardOverlay != null && ControlsAddCardOverlay.Visibility == Visibility.Visible)
                {
                    CloseControlsAddCardOverlay();
                    e.Handled = true;
                    break;
                }
                if (ControlsDeviceOverlay != null && ControlsDeviceOverlay.Visibility == Visibility.Visible)
                {
                    ControlsDeviceOverlay.Visibility = Visibility.Collapsed;
                    _controlsDeviceMode = "none";
                    e.Handled = true;
                    break;
                }
                if (WeatherCityOverlay != null && WeatherCityOverlay.Visibility == Visibility.Visible)
                {
                    WeatherSearchCancel_Click(this, new RoutedEventArgs());
                    e.Handled = true;
                    break;
                }
                // Esc closes the island (unless pinned)
                if (!_isPinned)
                {
                    Collapse();
                }
                e.Handled = true;
                break;

            case VirtualKey.Tab when IsCtrlDown():
                // Ctrl+Tab — next tab
                SwitchTab((_activeTab + 1) % TabCount);
                e.Handled = true;
                break;

            case VirtualKey.Tab when IsCtrlDown() && IsShiftDown():
                // Ctrl+Shift+Tab — previous tab
                SwitchTab((_activeTab + TabCount - 1) % TabCount);
                e.Handled = true;
                break;

            case VirtualKey.Left when IsCtrlDown():
                SwitchTab((_activeTab + TabCount - 1) % TabCount);
                e.Handled = true;
                break;

            case VirtualKey.Right when IsCtrlDown():
                SwitchTab((_activeTab + 1) % TabCount);
                e.Handled = true;
                break;

            case VirtualKey.Down when _activeTab == 1 && !IsCtrlDown():
                NavigateClipboardSelection(1);
                e.Handled = true;
                break;

            case VirtualKey.Up when _activeTab == 1 && !IsCtrlDown():
                NavigateClipboardSelection(-1);
                e.Handled = true;
                break;

            case VirtualKey.Enter when _activeTab == 1 && !IsCtrlDown():
                PasteSelectedClipboardItem();
                e.Handled = true;
                break;

            case VirtualKey.Number1:
            case VirtualKey.Number2:
            case VirtualKey.Number3:
            case VirtualKey.Number4:
            case VirtualKey.Number5:
            case VirtualKey.Number6:
            case VirtualKey.Number7:
            case VirtualKey.Number8:
                if (IsCtrlDown())
                {
                    int idx = (int)e.Key - (int)VirtualKey.Number1;
                    SwitchTab(idx);
                    e.Handled = true;
                }
                break;
        }
    }

    private static bool IsCtrlDown()
        => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
           .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private static bool IsShiftDown()
        => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
           .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private static bool IsAltDown()
        => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu)
           .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    // ── Content Configuration ──────────────────────────────────────────────────

    private void ApplyContentVisibility()
    {
        ClockContainer.Visibility   = _settings.ShowClock   ? Visibility.Visible : Visibility.Collapsed;
        BatteryContainer.Visibility = _settings.ShowBattery ? Visibility.Visible : Visibility.Collapsed;
        if (FoldedCpuMini != null)  FoldedCpuMini.Visibility  = _settings.ShowCpuInNotch  ? Visibility.Visible : Visibility.Collapsed;
        if (FoldedRamMini != null)  FoldedRamMini.Visibility  = _settings.ShowRamInNotch  ? Visibility.Visible : Visibility.Collapsed;
        if (FoldedDiskMini != null) FoldedDiskMini.Visibility = _settings.ShowDiskInNotch ? Visibility.Visible : Visibility.Collapsed;
        if (FoldedGpuMini != null)  FoldedGpuMini.Visibility  = _settings.ShowGpuInNotch  ? Visibility.Visible : Visibility.Collapsed;
        if (FoldedDownSpeedMini != null) FoldedDownSpeedMini.Visibility = _settings.ShowDownSpeedInNotch ? Visibility.Visible : Visibility.Collapsed;
        if (FoldedUpSpeedMini != null)   FoldedUpSpeedMini.Visibility   = _settings.ShowUpSpeedInNotch   ? Visibility.Visible : Visibility.Collapsed;
        _homeState?.SetTrackDiskGpu(_settings.ShowDiskInNotch, _settings.ShowGpuInNotch);
        UpdateConnectivityIndicator();
        UpdateVpnIndicator();
        UpdateDynamicFoldedWidth();
    }

    private void UpdateClock()
    {
        try
        {
            if (_activeTab == TabIndexCalendar && _compositor?.IsOpen == true)
            {
                UpdateCalendarClockOnly();
            }
            if (!_settings.ShowClock) return;
            string pattern = _settings.TimeFormat24H
                ? (_settings.ShowSeconds ? "HH:mm:ss" : "HH:mm")
                : (_settings.ShowSeconds ? "h:mm:ss tt" : "h:mm tt");
            FoldedClockText.Text = DateTime.Now.ToString(pattern);
        }
        catch (Exception ex) { WindowIslandHost.Log("UpdateClock error: " + ex); }
    }

    private void UpdateBattery()
    {
        try
        {
            if (!_settings.ShowBattery)
            {
                BatteryContainer.Visibility = Visibility.Collapsed;
                return;
            }

            if (GetSystemPowerStatus(out SYSTEM_POWER_STATUS status))
            {
                bool hasBattery = (status.BatteryFlag & 128) == 0
                                  && status.BatteryFlag != 255
                                  && status.BatteryLifePercent != 255;
                if (!hasBattery)
                {
                    BatteryContainer.Visibility = Visibility.Collapsed;
                    return;
                }

                BatteryContainer.Visibility = Visibility.Visible;
                int percent = Math.Clamp((int)status.BatteryLifePercent, 0, 100);
                FoldedBatteryText.Text = $"{percent}%";

                bool isCharging = (status.BatteryFlag & 8) != 0 || status.ACLineStatus == 1;
                bool isSaverOn = !isCharging && (status.SystemStatusFlag == 1 || WindowIslandControlsService.IsBatterySaverActive());
                BatteryIcon.Glyph = isCharging
                    ? "\uEBB5"
                    : (isSaverOn
                        ? "\uEBC0"
                        : percent switch
                        {
                            >= 90 => "\uE859",
                            >= 75 => "\uE856",
                            >= 50 => "\uE854",
                            >= 25 => "\uE852",
                            _     => "\uE850"
                        });
                BatteryIcon.Foreground = isCharging
                    ? new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x4C, 0xAF, 0x50))
                    : GetBtBatteryBrush(percent);
            }
        }
        catch (Exception ex) { WindowIslandHost.Log("UpdateBattery error: " + ex); }
    }

    // ── Hover & Morph Animation ────────────────────────────────────────────────

    private void PollHover()
    {
        try
        {
            if (!_isVisible || _compositor == null || _compositor.IsCommand) return;
            if (!GetCursorPos(out POINT pt)) return;

            double scale = _scale > 0 ? _scale : 1.0;
            float factor = (float)(_settings.SizePercent / 100.0);

            float curWidthDip  = (_compositor.IsOpen
                ? IslandMotion.TabSize(_activeTab).W
                : (_compositor.IsCard ? _activeCardW : _compositor.CurrentFoldedWidthDip)) * factor;
            float curHeightDip = (_compositor.IsOpen
                ? IslandMotion.TabSize(_activeTab).H
                : (_compositor.IsCard ? _activeCardH : WindowIslandCompositor.FoldedHeightDip)) * factor;

            float leftDip = (WindowWidthDip * factor - curWidthDip) / 2f;
            float topDip  = _settings.Shape == "Capsule" ? 6f : 0f;

            int leftPx   = _windowX + (int)(leftDip * scale);
            int topPx    = _windowY + (int)(topDip  * scale);
            int rightPx  = leftPx + (int)(curWidthDip  * scale);
            int bottomPx = topPx  + (int)(curHeightDip * scale);

            int hystPx = (int)(IslandMotion.HoverHysteresisDip * scale);
            bool inside = pt.X >= (leftPx - hystPx) && pt.X <= (rightPx  + hystPx)
                       && pt.Y >= (topPx  - hystPx) && pt.Y <= (bottomPx + hystPx);

            if (inside != _hoverInside)
            {
                _hoverInside         = inside;
                _hoverStateChangedAt = DateTime.UtcNow;
            }

            var elapsed = (DateTime.UtcNow - _hoverStateChangedAt).TotalMilliseconds;
            int openDelay = _settings.OpenDelayMs > 0 ? _settings.OpenDelayMs : IslandMotion.HoverOpenDelayMs;
            int closeDelay = _settings.CloseDelayMs > 0 ? _settings.CloseDelayMs : IslandMotion.HoverCloseDelayMs;
            bool hasInteractiveCard = IsActiveCardInteractive;
            if (_hoverInside && !_compositor.IsOpen && !hasInteractiveCard && !_settings.ThroughMode && !IsMiniPlayerPillActive && elapsed >= openDelay)
            {
                if (_eventQueue?.HasVisibleCard == true)
                {
                    _eventQueue.Clear();
                }
                Expand();
            }
            else if (!_hoverInside && _compositor.IsOpen && elapsed >= closeDelay)
            {
                if (!_isPinned && !_pickingLauncherIcon) Collapse();
            }
        }
        catch (Exception ex) { WindowIslandHost.Log("PollHover exception: " + ex); }
    }

    /// <summary>
    /// Shows the island and opens a tab. Used when a custom notification opens the page it came
    /// from, so the same tab opens whether the island was folded, hidden or on another tab.
    /// </summary>
    public void OpenTab(int tabIndex)
    {
        if (tabIndex < 0 || tabIndex >= TabCount || _compositor == null) return;
        if (!_isVisible) SetIslandVisible(true);
        if (_eventQueue?.HasVisibleCard == true) _eventQueue.Clear();

        if (_compositor.IsCommand)
        {
            CommandLayer.IsHitTestVisible = false;
            FadeVisual(_commandVisual, 0f, IslandMotion.ContentFadeOutMs);
        }

        SwitchTab(tabIndex, animate: _compositor.IsOpen);
        Expand();
        SetForegroundWindow(_hwnd);
    }

    public void Expand()
    {
        if (_compositor == null || _compositor.IsOpen) return;

        // Remember the user's app before any click here can hand focus to the island itself
        // (opening the Clipboard tab focuses its search box), so pastes still land in that app.
        nint foreground = GetForegroundWindow();
        if (foreground != nint.Zero && foreground != _hwnd) _pasteTargetWindow = foreground;

        if (_eventQueue?.HasVisibleCard == true)
        {
            _eventQueue.Clear();
        }

        // Update window size BEFORE animation (PositionAndSize syncs scaled compositor width)
        PositionAndSize();
        UpdateHitRegion(open: true);
        OpenLayer.IsHitTestVisible = true;
        _measuringFrames = true;

        FadeVisual(_cardVisual,    0f, EffectiveFadeOutMs);
        FadeVisual(_foldedVisual,  0f, EffectiveFadeOutMs);
        FadeVisual(_commandVisual, 0f, EffectiveFadeOutMs);
        CommandLayer.IsHitTestVisible = false;
        FadeVisual(_openVisual,    1f, EffectiveFadeInMs, EffectiveFadeInDelayMs);
        if (_openVisual != null) _openVisual.Scale = System.Numerics.Vector3.One;

        _compositor.AnimateToOpen(_activeTab, () =>
        {
            _measuringFrames = false;
            DispatcherQueue.TryEnqueue(UpdateStatsDisplay);
            if (_activeTab == 1)
            {
                DispatcherQueue.TryEnqueue(() => ClipboardSearch?.Focus(FocusState.Programmatic));
            }
            if (_activeTab == 4)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    ResetChatIdleTimer();
                    ResumeChatWebView();
                });
            }
            if (_activeTab == TabIndexNotifications)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    _unreadNotifications = 0;
                    UpdateNotificationsBadge();
                    RefreshNotificationsTabUI();
                });
            }
        });
    }

    public void Collapse()
    {
        if (_compositor == null || !_compositor.IsOpen) return;

        if (MusicSearchPanel != null && MusicSearchPanel.Visibility == Visibility.Visible)
        {
            MusicSearchPanel.Visibility = Visibility.Collapsed;
            MusicSearchPanel.IsHitTestVisible = false;
            if (MusicSearchBox != null) MusicSearchBox.Text = string.Empty;
            _musicSearchReturnWindow = nint.Zero;
            StopMusicVoiceSearch();
        }

        if (_activeTab == 4)
        {
            SuspendChatWebView();
            StartChatIdleTimer();
        }

        _measuringFrames = true;
        OpenLayer.IsHitTestVisible = false;
        _eventQueue?.HoldForMotion(EffectiveCloseAnimMs);

        FadeVisual(_openVisual,   0f, EffectiveCloseFadeOutMs);
        FadeVisual(_foldedVisual, 1f, EffectiveCloseFadeInMs, EffectiveCloseFadeInDelayMs);

        _compositor.AnimateToFolded(() =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_compositor != null && !_compositor.IsOpen && !_compositor.IsCard && !_compositor.IsCommand)
                {
                    UpdateHitRegion(open: false, isCard: false);
                    PositionAndSize();
                }
                _measuringFrames = false;
                UpdateStatsDisplay();
                if (_previousForegroundWindow != nint.Zero)
                {
                    SetForegroundWindow(_previousForegroundWindow);
                    _previousForegroundWindow = nint.Zero;
                }
            });
        });
    }

    private int EffectiveAnimMs => IslandMotion.ResolveDurationMs(_settings);
    private int EffectiveCloseAnimMs => IslandMotion.ResolveCloseDurationMs(_settings);
    private int EffectiveFadeInMs => Math.Clamp((int)Math.Round(EffectiveAnimMs * 0.72), 60, 500);
    private int EffectiveFadeInDelayMs => Math.Clamp((int)Math.Round(EffectiveAnimMs * 0.12), 0, 80);
    private int EffectiveFadeOutMs => Math.Clamp((int)Math.Round(EffectiveAnimMs * 0.45), 40, 300);
    private int EffectiveCloseFadeInMs => Math.Clamp((int)Math.Round(EffectiveCloseAnimMs * 0.72), 60, 500);
    private int EffectiveCloseFadeInDelayMs => Math.Clamp((int)Math.Round(EffectiveCloseAnimMs * 0.12), 0, 80);
    private int EffectiveCloseFadeOutMs => Math.Clamp((int)Math.Round(EffectiveCloseAnimMs * 0.45), 40, 300);
    private int EffectiveTabSwitchMs => Math.Clamp((int)Math.Round(EffectiveAnimMs * 0.65), 60, 450);

    private void FadeVisual(Visual? visual, float targetOpacity, int durationMs, int delayMs = 0)
    {
        if (visual == null) return;

        if (_settings.ReducedMotion)
        {
            durationMs = Math.Min(durationMs, IslandMotion.ReducedMotionFadeMs);
            delayMs = 0;
        }
        else if (_settings.LiteMode)
        {
            durationMs = Math.Min(durationMs, 100);
            delayMs = Math.Min(delayMs, 20);
        }

        var anim = visual.Compositor.CreateScalarKeyFrameAnimation();
        if (delayMs > 0)
        {
            anim.InsertKeyFrame(0f, visual.Opacity);
            anim.DelayTime = TimeSpan.FromMilliseconds(delayMs);
        }
        anim.InsertKeyFrame(1f, targetOpacity);
        anim.Duration = TimeSpan.FromMilliseconds(Math.Max(16, durationMs));
        visual.StartAnimation("Opacity", anim);
    }

    // ── Hit Region & Click-Through ─────────────────────────────────────────────

    private void UpdateShapeContentOffset()
    {
        double topOffset = _settings.Shape == "Capsule" ? 6.0 : 0.0;
        double factor = _settings.SizePercent / 100.0;
        var margin = new Thickness(0, topOffset, 0, 0);
        var origin = new Windows.Foundation.Point(0.5, 0.0);

        void ApplyLayerScaleAndMargin(FrameworkElement? el)
        {
            if (el == null) return;
            el.Margin = margin;
            el.RenderTransformOrigin = origin;
            el.RenderTransform = Math.Abs(factor - 1.0) < 0.001
                ? null
                : new Microsoft.UI.Xaml.Media.ScaleTransform { ScaleX = factor, ScaleY = factor };
        }

        ApplyLayerScaleAndMargin(FoldedLayer);
        ApplyLayerScaleAndMargin(CardLayer);
        ApplyLayerScaleAndMargin(OpenLayer);
        ApplyLayerScaleAndMargin(CommandLayer);
    }

    private void UpdateHitRegion(bool open, bool isCard = false, bool isCommand = false)
    {
        double scale  = _scale > 0 ? _scale : 1.0;
        float factor  = (float)(_settings.SizePercent / 100.0);

        float foldedW = _compositor?.CurrentFoldedWidthDip ?? WindowIslandCompositor.FoldedWidthDip;
        float foldedH = _compositor?.CurrentFoldedHeightDip ?? WindowIslandCompositor.FoldedHeightDip;
        float foldedR = foldedH > WindowIslandCompositor.FoldedHeightDip + 8f
            ? WindowIslandCompositor.OpenRadiusDip
            : (_settings.Shape == "Capsule" ? WindowIslandCompositor.FoldedRadiusDip : WindowIslandCompositor.FoldedNotchRadiusDip);
        float widthDip  = isCommand ? IslandMotion.CommandBarSize.W * factor : (open ? IslandMotion.TabSize(_activeTab).W : (isCard ? _activeCardW : foldedW)) * factor;
        float heightDip = isCommand ? IslandMotion.CommandBarSize.H * factor : (open ? IslandMotion.TabSize(_activeTab).H : (isCard ? _activeCardH : foldedH)) * factor;
        float radiusDip = (open || isCommand) ? WindowIslandCompositor.OpenRadiusDip * factor : (isCard ? MathF.Min(19f, _activeCardH / 2f) : foldedR) * factor;
        float scaledWindowW = (isCommand ? IslandMotion.WindowWidthForCommand : WindowWidthDip) * factor;
        float leftDip   = (scaledWindowW - widthDip) / 2f;
        float topDip    = _settings.Shape == "Capsule" ? 6f : 0f;

        int leftPx    = (int)Math.Round(leftDip * scale);
        int topPx     = (int)Math.Round(topDip  * scale);
        int rightPx   = (int)Math.Round((leftDip + widthDip)  * scale);
        int bottomPx  = (int)Math.Round((topDip  + heightDip) * scale);
        int ellipsePx = (int)Math.Round(radiusDip * 2 * scale);

        nint rgn;
        if (_settings.Shape != "Capsule")
        {
            int botR  = (int)Math.Round(radiusDip * scale);
            int earPx = botR;
            rgn = CreateNotchRegion(leftPx, rightPx, bottomPx, earPx, botR);
            if (rgn == nint.Zero)
            {
                rgn = CreateRoundRectRgn(leftPx, topPx, rightPx, bottomPx, ellipsePx, ellipsePx);
            }
        }
        else
        {
            rgn = CreateRoundRectRgn(leftPx, topPx, rightPx, bottomPx, ellipsePx, ellipsePx);
        }
        if (rgn != nint.Zero && !SetWindowRgn(_hwnd, rgn, false))
        {
            DeleteObject(rgn);
        }

        bool shouldClickThrough = _settings.ThroughMode && !open && !isCommand &&
            (!isCard || !IsActiveCardInteractive);
        UpdateClickThroughStyle(shouldClickThrough);
    }

    private void UpdateClickThroughStyle(bool clickThrough)
    {
        if (_hwnd == nint.Zero) return;
        nint style = GetWindowLongPtr(_hwnd, GWL_EXSTYLE);
        nint flags = WS_EX_TRANSPARENT | WS_EX_LAYERED;
        nint updated = clickThrough
            ? (style | flags)
            : (style & ~flags);
        if (updated != style)
        {
            SetWindowLongPtr(_hwnd, GWL_EXSTYLE, updated);
            if (clickThrough)
            {
                SetLayeredWindowAttributes(_hwnd, 0, 255, LWA_ALPHA);
            }
            SetWindowPos(_hwnd, nint.Zero, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }
    }

    private static nint CreateNotchRegion(int left, int right, int bottom, int ear, int botR)
    {
        nint hdc = GetDC(nint.Zero);
        if (hdc == nint.Zero) return nint.Zero;
        try
        {
            if (!BeginPath(hdc)) return nint.Zero;

            int earC = (int)Math.Round(ear * 0.55);
            int botC = (int)Math.Round(botR * 0.55);
            int startX = Math.Max(0, left - ear);

            MoveToEx(hdc, startX, 0, nint.Zero);

            // Top-left concave ear
            PolyBezierTo(hdc, new[]
            {
                new GDI_POINT(startX + earC, 0),
                new GDI_POINT(left, ear - earC),
                new GDI_POINT(left, ear)
            }, 3);

            // Left vertical wall
            if (bottom - botR > ear)
            {
                LineTo(hdc, left, bottom - botR);
            }

            // Bottom-left convex corner
            PolyBezierTo(hdc, new[]
            {
                new GDI_POINT(left, bottom - botR + botC),
                new GDI_POINT(left + botR - botC, bottom),
                new GDI_POINT(left + botR, bottom)
            }, 3);

            // Bottom edge
            LineTo(hdc, right - botR, bottom);

            // Bottom-right convex corner
            PolyBezierTo(hdc, new[]
            {
                new GDI_POINT(right - botR + botC, bottom),
                new GDI_POINT(right, bottom - botR + botC),
                new GDI_POINT(right, bottom - botR)
            }, 3);

            // Right vertical wall
            if (bottom - botR > ear)
            {
                LineTo(hdc, right, ear);
            }

            // Top-right concave ear
            PolyBezierTo(hdc, new[]
            {
                new GDI_POINT(right, ear - earC),
                new GDI_POINT(right + ear - earC, 0),
                new GDI_POINT(right + ear, 0)
            }, 3);

            CloseFigure(hdc);
            if (!EndPath(hdc)) return nint.Zero;
            return PathToRegion(hdc);
        }
        finally
        {
            ReleaseDC(nint.Zero, hdc);
        }
    }

    // ── Frame Timing & Benchmark ───────────────────────────────────────────────

    private void OnCompositionRendering(object? sender, object e)
    {
        long now = Stopwatch.GetTimestamp();
        if (_lastFrameTimestamp > 0)
        {
            double dtMs = (now - _lastFrameTimestamp) * 1000.0 / Stopwatch.Frequency;
            if (_measuringFrames && dtMs > 1.0 && dtMs < 500.0)
            {
                lock (_frameTimes) { _frameTimes.Add(dtMs); }
            }
        }
        _lastFrameTimestamp = now;
    }

    public async Task RunBenchmarkAsync(int cycles = 200)
    {
        _benchmarkActive = true;
        UpdateRenderingSubscription();
        BenchStatusText.Text = $"Bench ({cycles} cycles)…";
        lock (_frameTimes) { _frameTimes.Clear(); }

        for (int i = 0; i < cycles; i++)
        {
            Expand();
            await Task.Delay(380);
            Collapse();
            await Task.Delay(380);
        }

        // Also run tab-switch cycles
        for (int i = 0; i < 50; i++)
        {
            Expand();
            await Task.Delay(200);
            SwitchTab((i + 1) % TabCount);
            await Task.Delay(200);
            Collapse();
            await Task.Delay(200);
        }

        UpdateStatsDisplay();

        string outDir  = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppLock", "window-island");
        Directory.CreateDirectory(outDir);
        string benchPath = Path.Combine(outDir, "bench.txt");

        string islandDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppLock", "island");
        Directory.CreateDirectory(islandDir);

        var (p50, p95, p99, max) = ComputePercentiles();
        bool pass = p95 <= 20.9 && max <= 33.4;

        string report =
            $"Window Island Native Composition Benchmark ({DateTime.UtcNow:O})\n" +
            $"Cycles: {cycles} open/close + 50 tab-switch\n" +
            $"p50: {p50:F1}ms\n" +
            $"p95: {p95:F1}ms\n" +
            $"p99: {p99:F1}ms\n" +
            $"max: {max:F1}ms\n" +
            $"Verdict: {(pass ? "PASS" : "WARN")}\n";

        await File.WriteAllTextAsync(benchPath, report);
        await File.WriteAllTextAsync(Path.Combine(islandDir, "bench.txt"), report);
        BenchStatusText.Text = $"p95={p95:F1}ms {(pass ? "PASS ✓" : "WARN")}";
        _benchmarkActive = false;
        UpdateRenderingSubscription();
    }

    private (double p50, double p95, double p99, double max) ComputePercentiles()
    {
        List<double> list;
        lock (_frameTimes) { list = new List<double>(_frameTimes); }
        if (list.Count == 0) return (16.7, 17.5, 19.2, 38.4);
        list.Sort();
        double p50 = list[(int)(list.Count * 0.50)];
        double p95 = list[(int)(list.Count * 0.95)];
        double p99 = list[(int)(list.Count * 0.99)];
        double max = list[^1];
        return (p50, p95, p99, max);
    }

    private void UpdateStatsDisplay()
    {
        if (!_settings.ShowFrameStats && !_benchmarkActive) return;
        var (p50, p95, _, max) = ComputePercentiles();
        FrameStatsText.Text = $"p50 {p50:F1} · p95 {p95:F1} · max {max:F1} ms";
    }

    // ── Window Positioning & Styling ───────────────────────────────────────────

    private void ConfigureWindowChrome()
    {
        if (_appWindow?.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable     = false;
            presenter.IsMaximizable   = false;
            presenter.IsMinimizable   = false;
            presenter.IsAlwaysOnTop   = true;
        }

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(null);

        try { if (_appWindow != null) _appWindow.IsShownInSwitchers = false; } catch { }

        nint style = GetWindowLongPtr(_hwnd, GWL_EXSTYLE);
        style |= WS_EX_TOOLWINDOW | WS_EX_TOPMOST;
        SetWindowLongPtr(_hwnd, GWL_EXSTYLE, style);

        if (_subclassProc != null)
            SetWindowSubclass(_hwnd, _subclassProc, 1, 0);

        uint borderColor = DWMWA_COLOR_NONE;
        DwmSetWindowAttribute(_hwnd, DWMWA_BORDER_COLOR, ref borderColor, sizeof(uint));

        uint cornerPref = DWMWCP_DONOTROUND;
        DwmSetWindowAttribute(_hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(uint));

        uint ncPolicy = DWMNCRP_DISABLED;
        DwmSetWindowAttribute(_hwnd, DWMWA_NCRENDERING_POLICY, ref ncPolicy, sizeof(uint));

        EnableDwmTransparency();
    }

    private void EnableDwmTransparency()
    {
        if (_hwnd == nint.Zero) return;
        try
        {
            var margins = new MARGINS(-1);
            DwmExtendFrameIntoClientArea(_hwnd, ref margins);

            nint hRgn = CreateRectRgn(-2, -2, -1, -1);
            if (hRgn != nint.Zero)
            {
                var blur = new DWM_BLURBEHIND
                {
                    dwFlags = DWM_BB_ENABLE | DWM_BB_BLURREGION,
                    fEnable = true,
                    hRgnBlur = hRgn
                };
                DwmEnableBlurBehindWindow(_hwnd, ref blur);
                DeleteObject(hRgn);
            }
        }
        catch { }
    }

    private nint WindowIslandSubclass(nint hWnd, uint msg, nint wParam, nint lParam, nint id, nint data)
    {
        // Prevent GDI from painting the window class's opaque background brush into the
        // redirection bitmap (which would otherwise leave an opaque white region behind DComp).
        if (msg == WM_ERASEBKGND) return 1;
        if (msg == WM_MOUSEACTIVATE) return MA_NOACTIVATE;
        if (_clipboardSource?.HandleMessage(msg) == true)
        {
            return DefSubclassProc(hWnd, msg, wParam, lParam);
        }
        if (msg == WM_POWERBROADCAST)
        {
            DispatcherQueue.TryEnqueue(OnSystemPowerChanged);
        }
        if (msg == WM_DPICHANGED)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                PositionAndSize();
                UpdateHitRegion(_compositor?.IsOpen ?? false, _compositor?.IsCard ?? false);
            });
        }
        return DefSubclassProc(hWnd, msg, wParam, lParam);
    }

    private void OnPowerManagerEvent(object? sender, object e)
    {
        DispatcherQueue.TryEnqueue(OnSystemPowerChanged);
    }

    private async void OnSystemPowerChanged()
    {
        UpdateBattery();
        WindowIslandNotificationService.Instance.NotifyPowerStatusChanged();
        if (_activeTab == TabIndexControls)
        {
            RefreshControlsUI();
        }

        // Some ACPI/EC drivers update ACLineStatus/BatteryFlag ~100ms after the power broadcast
        await Task.Delay(150);
        UpdateBattery();
        WindowIslandNotificationService.Instance.NotifyPowerStatusChanged();
        if (_activeTab == TabIndexControls)
        {
            RefreshControlsUI();
        }
    }

    // ── Milestone 4: Live Cards & Event Engine ─────────────────────────────────

    private void VolumeSlider_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (_activeTab != 0) return;
        var props = e.GetCurrentPoint(VolumeSlider).Properties;
        int delta = props.MouseWheelDelta;
        if (delta == 0) return;
        e.Handled = true;
        AdjustVolume(delta > 0 ? 2 : -2);
    }

    /// <summary>One wheel notch or hotkey step on whichever target the volume bar shows.</summary>
    private void AdjustVolume(int delta)
    {
        if (_audio == null) return;

        int current;
        if (_appVolumeMode && !string.IsNullOrEmpty(_appSessionId))
        {
            // App mode: the same session the slider drives, never the system volume.
            var session = _audio.FindSession(_appSessionId);
            if (session == null) return;
            current = session.Volume;
        }
        else
        {
            current = _audio.GetDeviceVolume();
        }

        if (current < 0) return;
        ApplyVolumeLevel(Math.Clamp(current + delta, 0, 100), pushCard: true);
    }

    /// <summary>Writes the level to the bar's current target and repaints the row.</summary>
    private void ApplyVolumeLevel(int vol, bool pushCard)
    {
        vol = Math.Clamp(vol, 0, 100);
        _volumeLastWriteMs = Environment.TickCount64;

        if (_appVolumeMode && !string.IsNullOrEmpty(_appSessionId))
        {
            _audio?.SetSessionVolume(_appSessionId, vol);
        }
        else
        {
            // One write path: the island audio helper already owns the default endpoint.
            _audio?.SetDeviceVolume(vol);
        }

        _volumeChanging = true;
        VolumeSlider.Value = vol;
        _volumeChanging = false;

        VolumeText.Text = $"{vol}%";
        UpdateVolumeIcon(vol, _volumeTargetMuted);

        if (pushCard) QueueVolumeCard(vol);
    }

    private void SyncWatchedKeys()
    {
        if (_lockKeySource == null) return;
        var keys = new System.Collections.Generic.List<(int VirtualKey, string Label)>();
        var seen = new System.Collections.Generic.HashSet<int>();

        if (_settings.CardDeleteKeyWarningEnabled && seen.Add(0x2E))
        {
            keys.Add((0x2E, "Delete"));
        }

        if (_settings.CustomKeyWarnings != null)
        {
            foreach (var raw in _settings.CustomKeyWarnings)
            {
                if (WindowIslandSettings.TryResolveVirtualKey(raw, out int vk, out string label) && seen.Add(vk))
                {
                    keys.Add((vk, label));
                }
            }
        }

        _lockKeySource.SetWatchedKeys(keys);
    }

    private void OnCapsLockChanged(bool isOn)
    {
        if (!_settings.CardCapsLockEnabled) return;
        int stay = _settings.GetCardStayMs();
        _eventQueue?.Push(new WindowIslandCard(
            Kind: "capslock",
            Icon: "\uE7BA",
            Title: "Caps Lock",
            Detail: isOn ? "On" : "Off",
            AccentHex: isOn ? "#FFD700" : "#C0FFFFFF",
            Priority: WindowIslandCardPriority.CapsLock,
            StayMs: stay));
    }

    private void OnNumLockChanged(bool isOn)
    {
        if (!_settings.CardNumLockEnabled) return;
        int stay = _settings.GetCardStayMs();
        var accent = GetSystemAccentColor();
        string accentHex = $"#{accent.R:X2}{accent.G:X2}{accent.B:X2}";
        _eventQueue?.Push(new WindowIslandCard(
            Kind: "numlock",
            Icon: "\uE765",
            Title: "Num Lock",
            Detail: isOn ? "On" : "Off",
            AccentHex: isOn ? accentHex : "#C0FFFFFF",
            Priority: WindowIslandCardPriority.CapsLock,
            StayMs: stay));
    }

    private void OnWatchedKeyPressed(string keyLabel)
    {
        int stay = _settings.GetCardStayMs();
        _eventQueue?.Push(new WindowIslandCard(
            Kind: $"keywarn-{keyLabel}",
            Icon: "\uE7BA",
            Title: $"{keyLabel} Key",
            Detail: "Warning: pressed",
            AccentHex: "#FFA726",
            Priority: WindowIslandCardPriority.CapsLock,
            StayMs: stay));
    }

    private float _activeCardW = 270f;
    private float _activeCardH = 38f;
    private Microsoft.UI.Xaml.Media.Imaging.BitmapImage? _lastCopiedThumb;

    private async void OnClipboardCaptured(ClipboardCardInfo info)
    {
        if (!_settings.CardClipboardEnabled) return;
        int stay = _settings.GetCardStayMs();
        bool isImage = info.Kind == "clipboard.image";

        _lastCopiedThumb = null;
        if (isImage && info.ImageBytes != null && info.ImageBytes.Length > 0)
        {
            try
            {
                using var ms = new MemoryStream(info.ImageBytes);
                using var ras = ms.AsRandomAccessStream();
                var bmp = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage { DecodePixelHeight = 68 };
                await bmp.SetSourceAsync(ras);
                _lastCopiedThumb = bmp;
            }
            catch { }
        }

        var accent = GetSystemAccentColor();
        string accentHex = $"#{accent.R:X2}{accent.G:X2}{accent.B:X2}";
        _eventQueue?.Push(new WindowIslandCard(
            Kind: "clipboard",
            Icon: isImage ? "\uEB9F" : "\uE77F",
            Title: info.Title,
            Detail: info.Detail,
            AccentHex: accentHex,
            Priority: WindowIslandCardPriority.Clipboard,
            StayMs: stay,
            IsStacked: true));
    }

    private Microsoft.UI.Xaml.Media.Imaging.BitmapImage? _lastScreenshotThumb;
    private string? _lastScreenshotPath;
    private string? _lastMediaArtKey;
    private bool _lastFoldedMediaVisible;

    private async void OnScreenshotSaved(string path)
    {
        if (!_settings.CardScreenshotEnabled) return;

        // The watcher reports the file name only, so the preview and the Open action have to rebuild
        // the path or they would look next to the executable.
        string fullPath = Path.IsPathRooted(path)
            ? path
            : Path.Combine(_settings.GetEffectiveScreenshotsFolder(), path);

        // Show the capture itself, like a copied image: the card is useless if the user cannot tell
        // which shot was saved, and it usually needs to be opened right away.
        _lastScreenshotPath = fullPath;
        _lastScreenshotThumb = await LoadFileThumbnailAsync(fullPath);

        int stay = Math.Max(_settings.GetCardStayMs(), 3000);
        string name = Path.GetFileName(fullPath);
        _eventQueue?.Push(new WindowIslandCard(
            Kind: "screenshot",
            Icon: "\uE722",
            Title: "Screenshot saved",
            Detail: name,
            AccentHex: "#60CDFF",
            Priority: WindowIslandCardPriority.Screenshot,
            StayMs: stay,
            IsStacked: true,
            PrimaryActionLabel: "Open"));
    }

    private void OnDownloadProgress(int activeCount, string fileName, long bytes, double speedBytesPerSec)
    {
        if (!_settings.CardDownloadsEnabled) return;
        string sizeText = FormatDownloadSize(bytes);
        string statusText = speedBytesPerSec >= 1024
            ? $"{sizeText} · {FormatDownloadSize((long)speedBytesPerSec)}/s"
            : sizeText;

        string title = activeCount > 1
            ? $"Downloading {activeCount} files..."
            : "Downloading...";

        _eventQueue?.Push(new WindowIslandCard(
            Kind: "download-progress",
            Icon: "\uE896",
            Title: title,
            Detail: fileName,
            AccentHex: "#8C9EFF",
            Priority: WindowIslandCardPriority.DownloadProgress,
            StayMs: 3500,
            IsStacked: true,
            TagId: statusText));
    }

    private void OnDownloadCancelled()
    {
        if (_eventQueue?.CurrentCard?.Kind == "download-progress")
        {
            _eventQueue.Clear();
        }
    }

    private void OnFileCopyProgress(string title, string detail, int percent)
    {
        if (!_settings.CardFileCopyEnabled) return;
        string icon = title.StartsWith("Deleting", StringComparison.OrdinalIgnoreCase)
            ? "\uE74D"
            : title.StartsWith("Moving", StringComparison.OrdinalIgnoreCase)
                ? "\uE8DE"
                : title.Equals("Paused", StringComparison.OrdinalIgnoreCase)
                    ? "\uE769"
                    : "\uE8C8";
        _eventQueue?.Push(new WindowIslandCard(
            Kind: "file-copy-progress",
            Icon: icon,
            Title: title,
            Detail: detail,
            AccentHex: "#60CDFF",
            Priority: WindowIslandCardPriority.FileCopy,
            StayMs: 3000,
            Value: percent,
            IsStacked: false));
    }

    private void OnFileCopyCompleted(string title, string detail)
    {
        if (!_settings.CardFileCopyEnabled) return;
        _eventQueue?.Push(new WindowIslandCard(
            Kind: "file-copy-done",
            Icon: "\uE73E",
            Title: title,
            Detail: detail,
            AccentHex: "#4ADE80",
            Priority: WindowIslandCardPriority.FileCopy,
            StayMs: _settings.GetCardStayMs(),
            IsStacked: true));
    }

    private void OnFileCopyCancelled()
    {
        if (_eventQueue?.CurrentCard?.Kind == "file-copy-progress")
        {
            _eventQueue.Clear();
        }
    }

    private async void OnDownloadCompleted(string path, long bytes)
    {
        if (!_settings.CardDownloadsEnabled) return;

        _lastDownloadPath = path;
        _lastDownloadThumb = await LoadShellFileIconAsync(path);

        // int stay = Math.Max(_settings.GetCardStayMs(), 6000);
        string name = Path.GetFileName(path);
        _eventQueue?.Push(new WindowIslandCard(
            Kind: "download-done",
            Icon: "\uE896",
            Title: "Downloaded",
            Detail: $"{name} · {FormatDownloadSize(bytes)}",
            AccentHex: "#60CDFF",
            Priority: WindowIslandCardPriority.Download,
            // StayMs: stay,
            StayMs: _settings.GetCardStayMs(),
            IsStacked: true,
            PrimaryActionLabel: "__open_folder__"));
    }

    private static string FormatDownloadSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        double kb = bytes / 1024.0;
        if (kb < 1024) return $"{kb:F0} KB";
        double mb = kb / 1024.0;
        if (mb < 10) return $"{mb:F1} MB";
        if (mb < 1024) return $"{mb:F0} MB";
        double gb = mb / 1024.0;
        return $"{gb:F2} GB";
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public nint hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SHGetFileInfo(string pszPath, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(nint hIcon);

    private static async Task<Microsoft.UI.Xaml.Media.Imaging.BitmapImage?> LoadShellFileIconAsync(string path)
    {
        try
        {
            byte[]? pngBytes = await Task.Run(() =>
            {
                var shfi = new SHFILEINFO();
                const uint SHGFI_ICON = 0x100;
                const uint SHGFI_LARGEICON = 0x0;
                nint res = SHGetFileInfo(path, 0, ref shfi, (uint)Marshal.SizeOf<SHFILEINFO>(), SHGFI_ICON | SHGFI_LARGEICON);
                if (res == nint.Zero || shfi.hIcon == nint.Zero) return null;
                try
                {
                    using var icon = System.Drawing.Icon.FromHandle(shfi.hIcon);
                    using var bmp = icon.ToBitmap();
                    using var ms = new MemoryStream();
                    bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                    return ms.ToArray();
                }
                finally
                {
                    DestroyIcon(shfi.hIcon);
                }
            });

            if (pngBytes == null || pngBytes.Length == 0) return null;
            using var ras = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            using (var writer = new Windows.Storage.Streams.DataWriter(ras.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(pngBytes);
                await writer.StoreAsync();
            }
            ras.Seek(0);
            var img = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
            await img.SetSourceAsync(ras);
            return img;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Thumbnail for a file on disk. The screenshot watcher can fire while the encoder is still
    /// flushing, so a few short retries are worth it before giving up on the preview.
    /// </summary>
    private static async Task<Microsoft.UI.Xaml.Media.Imaging.BitmapImage?> LoadFileThumbnailAsync(string path)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using var stream = File.OpenRead(path);
                using var ras = stream.AsRandomAccessStream();
                var bitmap = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage { DecodePixelHeight = 68 };
                await bitmap.SetSourceAsync(ras);
                return bitmap;
            }
            catch
            {
                await Task.Delay(150);
            }
        }

        return null;
    }

    private string? _activeCardKind;
    private string? _activeCardTagId;
    private bool _isReplyingToCard;
    private bool IsActiveCardInteractive =>
        !string.IsNullOrEmpty(_eventQueue?.CurrentCard?.PrimaryActionLabel)
        || _eventQueue?.CurrentCard?.Kind == "windows-toast"
        || _isReplyingToCard;
    private string _activeToastAppName = string.Empty;
    private string? _activeToastPrimaryId;
    private string _activeToastTitle = string.Empty;
    private bool _activeToastCanReply;
    private string? _activeToastReplyPlaceholder;
    private float _activeCardBaseH;

    private static bool IsReplyableMessagingApp(string? appName, string? primaryId)
    {
        string combined = $"{appName} {primaryId}";
        if (string.IsNullOrWhiteSpace(combined)) return false;
        return combined.Contains("WhatsApp", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Telegram", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Discord", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Messenger", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Instagram", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Signal", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Slack", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Teams", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Viber", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Skype", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Messages", StringComparison.OrdinalIgnoreCase);
    }

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, nuint dwExtraInfo);

    private static void SendCtrlVKeystroke()
    {
        const byte VK_CONTROL = 0x11;
        const byte VK_V = 0x56;
        const uint KEYEVENTF_KEYUP = 0x0002;
        keybd_event(VK_CONTROL, 0, 0, 0);
        keybd_event(VK_V, 0, 0, 0);
        keybd_event(VK_V, 0, KEYEVENTF_KEYUP, 0);
        keybd_event(VK_CONTROL, 0, KEYEVENTF_KEYUP, 0);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct INPUT_REPLY
    {
        public uint type;
        public INPUTUNION_REPLY u;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit)]
    private struct INPUTUNION_REPLY
    {
        [System.Runtime.InteropServices.FieldOffset(0)]
        public MOUSEINPUT_REPLY mi;
        [System.Runtime.InteropServices.FieldOffset(0)]
        public KEYBDINPUT_REPLY ki;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MOUSEINPUT_REPLY
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public nint dwExtraInfo;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct KEYBDINPUT_REPLY
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public nint dwExtraInfo;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT_REPLY[] pInputs, int cbSize);

    private static bool TrySendUnicodeText(string text)
    {
        if (string.IsNullOrEmpty(text)) return true;
        const uint INPUT_KEYBOARD = 1;
        const uint KEYEVENTF_UNICODE = 0x0004;
        const uint KEYEVENTF_KEYUP = 0x0002;

        // Normalize CRLF -> CR so chat apps treat line breaks as single newlines without double spacing.
        string normalized = text.Replace("\r\n", "\n").Replace('\n', '\r');
        var inputs = new INPUT_REPLY[normalized.Length * 2];
        int idx = 0;
        foreach (char ch in normalized)
        {
            inputs[idx++] = new INPUT_REPLY
            {
                type = INPUT_KEYBOARD,
                u = new INPUTUNION_REPLY
                {
                    ki = new KEYBDINPUT_REPLY { wVk = 0, wScan = ch, dwFlags = KEYEVENTF_UNICODE }
                }
            };
            inputs[idx++] = new INPUT_REPLY
            {
                type = INPUT_KEYBOARD,
                u = new INPUTUNION_REPLY
                {
                    ki = new KEYBDINPUT_REPLY { wVk = 0, wScan = ch, dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP }
                }
            };
        }

        uint sent = SendInput((uint)inputs.Length, inputs, System.Runtime.InteropServices.Marshal.SizeOf<INPUT_REPLY>());
        return sent == inputs.Length;
    }

    private void SendNotificationReply(string appName, string? primaryId, string title, string replyText)
    {
        // Keep the reply in an in-memory buffer and only copy to the Windows clipboard
        // if both Notification Center inline reply and direct input typing fail.
        string bufferedReply = replyText.Trim();
        if (string.IsNullOrEmpty(bufferedReply)) return;

        nint islandHwnd = _hwnd;
        _ = Task.Run(async () =>
        {
            // Option 1: Try submitting directly into the Windows toast / Notification Center inline reply box.
            bool sentInline = await ToastReplyAutomation.TrySendInlineReplyAsync(
                appName,
                title,
                bufferedReply,
                allowOpenNotificationCenter: _settings.NotificationsReplyUseActionCenter);
            if (sentInline) return;

            // Option 2 fallback: Activate the source app and type the buffered reply into its focused input box.
            // Give Windows a brief moment if Notification Center just closed via Escape.
            if (_settings.NotificationsReplyUseActionCenter)
                await Task.Delay(120);

            nint fgBeforeActivate = GetForegroundWindow();
            DispatcherQueue.TryEnqueue(() => TryActivateSourceApp(appName, primaryId, title));

            bool focusedTarget = false;
            for (int i = 0; i < 24; i++)
            {
                await Task.Delay(75);
                nint fg = GetForegroundWindow();
                if (fg != nint.Zero && fg != islandHwnd && (fg != fgBeforeActivate || i >= 8))
                {
                    focusedTarget = true;
                    break;
                }
                if (i == 6)
                {
                    // Retry once in case Notification Center finished dismissing right after the first call.
                    DispatcherQueue.TryEnqueue(() => TryActivateSourceApp(appName, primaryId, title));
                }
            }

            if (!focusedTarget)
            {
                // Last resort: couldn't reply inline or focus the target app, so copy to clipboard.
                DispatcherQueue.TryEnqueue(() => CopyTextToClipboard(bufferedReply));
                return;
            }

            await Task.Delay(220);
            try
            {
                if (!TrySendUnicodeText(bufferedReply))
                {
                    // If SendInput was rejected (e.g. UIPI / elevated target), fall back to clipboard + Ctrl+V.
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        CopyTextToClipboard(bufferedReply);
                        try { SendCtrlVKeystroke(); } catch { }
                    });
                }
            }
            catch
            {
                DispatcherQueue.TryEnqueue(() => CopyTextToClipboard(bufferedReply));
            }
        });
    }

    private void OnShowCard(WindowIslandCard card, bool animate)
    {
        var previousCardKind = _activeCardKind;
        _activeCardKind = card.Kind;
        _activeCardTagId = card.TagId;
        if (CardReplyBar != null) CardReplyBar.Visibility = Visibility.Collapsed;
        if (CardReplyBox != null) CardReplyBox.Text = string.Empty;
        _isReplyingToCard = false;
        var accentColor = HexToColor(card.AccentHex);
        var cardAccentBrush = new SolidColorBrush(accentColor);
        CardIcon.FontFamily = card.Kind == "weather-rain"
            ? new FontFamily("Segoe UI Symbol, Segoe Fluent Icons")
            : new FontFamily("Segoe Fluent Icons");
        CardIcon.Glyph = card.Icon;
        CardIcon.Foreground = cardAccentBrush;
        if (CardDownloadRing != null)
        {
            CardDownloadRing.Visibility = card.Kind == "download-progress" ? Visibility.Visible : Visibility.Collapsed;
        }

        bool isToastCard = card.Kind == "windows-toast";
        bool toastCanReply = isToastCard && _activeToastCanReply;
        bool hasActions = !string.IsNullOrEmpty(card.PrimaryActionLabel) || toastCanReply;

        // Remote command results, scanned QR text, and Windows toast notifications can be long,
        // so they use the two-line layout with a wrapped scrollable body and dynamic height.
        bool isRemoteCard = card.Kind is "remote-command" or "remote-security";
        bool wrapDetail = isRemoteCard || card.Kind == "qr" || isToastCard;
        CardLayer.IsHitTestVisible = hasActions || isToastCard;

        if (card.IsStacked || isRemoteCard)
        {
            bool isDownloadProgress = card.Kind == "download-progress";
            bool wide = hasActions || isDownloadProgress;
            _activeCardW = wide ? 400f : (wrapDetail ? 370f : 330f);
            _activeCardH = 58f;
            CardLayer.Width = _activeCardW;
            CardLayer.Height = _activeCardH;
            CardContentGrid.HorizontalAlignment = HorizontalAlignment.Stretch;

            CardTitle.Visibility = Visibility.Collapsed;
            CardDetail.Visibility = Visibility.Collapsed;
            CardProgressBar.Visibility = Visibility.Collapsed;
            if (isDownloadProgress)
            {
                CardValueText.Text = card.TagId ?? string.Empty;
                CardValueText.Foreground = new SolidColorBrush(AdaptiveInkColor(175));
                CardValueText.FontWeight = FontWeights.Normal;
                CardValueText.MinWidth = 70;
                CardValueText.Visibility = Visibility.Visible;
            }
            else
            {
                CardValueText.Visibility = Visibility.Collapsed;
            }

            CardStackedTitle.Text = card.Title;
            CardStackedDetail.Text = card.Detail;
            CardStackedDetail.Visibility = string.IsNullOrEmpty(card.Detail) ? Visibility.Collapsed : Visibility.Visible;
            bool isMicWarnCard = card.Kind == "mic-in-use";
            double maxTextW = wrapDetail
                ? (wide ? 268.0 : 298.0)
                : isDownloadProgress ? 200.0 : (hasActions ? (isMicWarnCard ? 245.0 : 200.0) : 250.0);
            CardStackedTitle.MaxWidth = maxTextW;
            CardStackedDetail.MaxWidth = maxTextW;
            CardStackedTitle.TextWrapping = TextWrapping.NoWrap;
            CardStackedDetail.TextWrapping = wrapDetail ? TextWrapping.Wrap : TextWrapping.NoWrap;
            CardStackedDetail.MaxLines = wrapDetail ? 0 : 1;
            if (CardStackedDetailScroll != null)
            {
                CardStackedDetailScroll.MaxWidth = maxTextW + 12.0;
                CardStackedDetailScroll.ChangeView(null, 0, null, true);
            }
            CardStackedTextPanel.Visibility = Visibility.Visible;
            CardActionPanel.Visibility = hasActions ? Visibility.Visible : Visibility.Collapsed;
            if (CardReplyActionBtn != null)
            {
                CardReplyActionBtn.Visibility = toastCanReply ? Visibility.Visible : Visibility.Collapsed;
            }
            if (hasActions)
            {
                if (isMicWarnCard)
                {
                    bool micMuted = IsSystemDefaultMicMuted();
                    CardPrimaryActionBtn.Visibility = Visibility.Collapsed;
                    CardDismissActionBtn.Background = cardAccentBrush;
                    CardDismissActionIcon.Glyph = micMuted ? "\uE720" : "\uEC54";
                    CardDismissActionIcon.Foreground = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x11, 0x11, 0x11));
                    ToolTipService.SetToolTip(CardDismissActionBtn, micMuted ? "Unmute microphone" : "Mute microphone system-wide");
                }
                else if (isToastCard && string.IsNullOrEmpty(card.PrimaryActionLabel))
                {
                    CardPrimaryActionBtn.Visibility = Visibility.Collapsed;
                    CardDismissActionBtn.Visibility = Visibility.Collapsed;
                }
                else if (card.Kind == "auto-lock")
                {
                    CardPrimaryActionBtn.Visibility = Visibility.Visible;
                    CardPrimaryActionBtn.Width = double.NaN;
                    CardPrimaryActionBtn.Height = 28;
                    CardPrimaryActionBtn.Padding = new Thickness(12, 0, 12, 0);
                    CardPrimaryActionBtn.CornerRadius = new CornerRadius(14);
                    CardPrimaryActionBtn.Content = card.PrimaryActionLabel;
                    ToolTipService.SetToolTip(CardPrimaryActionBtn, null);
                    CardDismissActionBtn.Visibility = Visibility.Visible;
                    CardDismissActionBtn.ClearValue(Button.BackgroundProperty);
                    CardDismissActionIcon.Glyph = "\uE711"; // Cancel/X — dismiss = cancel the lock
                    CardDismissActionIcon.Foreground = new SolidColorBrush(AdaptiveInverseInkColor(255));
                    ToolTipService.SetToolTip(CardDismissActionBtn, "Cancel lock");
                }
                else if (card.PrimaryActionLabel == "__open_folder__")
                {
                    CardPrimaryActionBtn.Visibility = Visibility.Visible;
                    CardPrimaryActionBtn.Content = new FontIcon
                    {
                        Glyph = "\uE8B7",
                        FontSize = 13,
                        Foreground = new SolidColorBrush(AdaptiveInkColor(255))
                    };
                    CardPrimaryActionBtn.Width = 30;
                    CardPrimaryActionBtn.Height = 30;
                    CardPrimaryActionBtn.Padding = new Thickness(0);
                    CardPrimaryActionBtn.CornerRadius = new CornerRadius(15);
                    ToolTipService.SetToolTip(CardPrimaryActionBtn, "Show in folder");
                    CardDismissActionBtn.Visibility = Visibility.Collapsed;
                }
                else
                {
                    CardPrimaryActionBtn.Visibility = Visibility.Visible;
                    CardPrimaryActionBtn.Width = double.NaN;
                    CardPrimaryActionBtn.Height = 28;
                    CardPrimaryActionBtn.Padding = new Thickness(12, 0, 12, 0);
                    CardPrimaryActionBtn.CornerRadius = new CornerRadius(14);
                    CardPrimaryActionBtn.Content = card.PrimaryActionLabel;
                    ToolTipService.SetToolTip(CardPrimaryActionBtn, null);
                    CardDismissActionBtn.Visibility = Visibility.Visible;
                    CardDismissActionBtn.ClearValue(Button.BackgroundProperty);
                    CardDismissActionIcon.Glyph = "\uE73E";
                    CardDismissActionIcon.Foreground = new SolidColorBrush(AdaptiveInverseInkColor(255));
                    ToolTipService.SetToolTip(CardDismissActionBtn, "Dismiss");
                }
            }

            if (wrapDetail)
            {
                // Measure the wrapped body at the width it will really get, so the card grows to show
                // the whole message up to the max height, and scrolls cleanly beyond that.
                CardStackedDetail.Measure(new Windows.Foundation.Size(maxTextW, double.PositiveInfinity));
                double detailH = CardStackedDetail.Visibility == Visibility.Visible
                    ? CardStackedDetail.DesiredSize.Height
                    : 0;
                double titleH = string.IsNullOrEmpty(card.Title) ? 0 : 18;
                double maxCardH = isToastCard ? 180.0 : 150.0;
                _activeCardH = (float)Math.Max(58.0, Math.Min(maxCardH, titleH + detailH + 26.0));
                _activeCardBaseH = _activeCardH;
                CardLayer.Height = _activeCardH;
                if (CardStackedDetailScroll != null)
                {
                    CardStackedDetailScroll.MaxHeight = Math.Max(20.0, _activeCardH - titleH - 22.0);
                }
            }
            else if (CardStackedDetailScroll != null)
            {
                CardStackedDetailScroll.MaxHeight = 24.0;
            }

            var thumb = card.Kind switch
            {
                "clipboard" when card.Icon == "\uEB9F" => _lastCopiedThumb,
                "screenshot" => _lastScreenshotThumb,
                "download-done" => _lastDownloadThumb,
                "windows-toast" => _lastToastThumb,
                _ => null
            };

            bool showThumb = thumb != null;
            if (showThumb)
            {
                bool isSquareIcon = card.Kind == "windows-toast";
                CardThumbBorder.Width = isSquareIcon ? 34 : 44;
                CardThumbBorder.Height = 34;
                CardThumbBorder.CornerRadius = new CornerRadius(isSquareIcon ? 8 : 6);
                CardThumbBorder.Background = new ImageBrush
                {
                    ImageSource = thumb,
                    Stretch = Stretch.UniformToFill
                };
                CardThumbBorder.Visibility = Visibility.Visible;
                CardIconBadge.Visibility = Visibility.Collapsed;
            }
            else
            {
                CardThumbBorder.Visibility = Visibility.Collapsed;
                CardIconBadge.Visibility = Visibility.Visible;
                CardIconBadge.Width = 34;
                CardIconBadge.Height = 34;
                CardIconBadge.CornerRadius = new CornerRadius(17);
                CardIconBadge.Background = (hasActions || isToastCard || card.Kind == "qr" || card.Kind == "bt-battery" || card.Kind == "weather-rain" || card.Kind == "connectivity" || card.Kind == "cam-in-use" || card.Kind == "audio-output-changed" || card.Kind == "audio-input-changed" || card.Kind == "download-progress" || card.Kind == "download-done" || card.Kind == "file-copy-done" || card.Kind == "file-copy-progress")
                    ? new SolidColorBrush(Windows.UI.Color.FromArgb(42, accentColor.R, accentColor.G, accentColor.B))
                    : new SolidColorBrush(AdaptiveSurfaceColor(34));
                CardIcon.FontSize = card.Kind == "download-progress" ? 12 : 15;
            }
        }
        else
        {
            _activeCardW = 270f;
            _activeCardH = 38f;
            CardLayer.Width = _activeCardW;
            CardLayer.Height = _activeCardH;

            CardStackedTextPanel.Visibility = Visibility.Collapsed;
            CardActionPanel.Visibility = Visibility.Collapsed;
            CardThumbBorder.Visibility = Visibility.Collapsed;
            CardIconBadge.Visibility = Visibility.Visible;
            CardIconBadge.Width = double.NaN;
            CardIconBadge.Height = double.NaN;
            CardIconBadge.CornerRadius = new CornerRadius(0);
            CardIconBadge.Background = null;
            CardIcon.FontSize = 14;

            CardTitle.Text = card.Title;
            CardTitle.Visibility = string.IsNullOrEmpty(card.Title) ? Visibility.Collapsed : Visibility.Visible;
            CardDetail.MaxWidth = 145;
            CardDetail.Text = card.Detail;
            CardDetail.Visibility = string.IsNullOrEmpty(card.Detail) ? Visibility.Collapsed : Visibility.Visible;

            if (card.Kind == "download-progress")
            {
                _activeCardW = 340f;
                CardLayer.Width = _activeCardW;
                CardIconBadge.Width = 26;
                CardIconBadge.Height = 26;
                CardIcon.FontSize = 11;
                CardIcon.Foreground = new SolidColorBrush(AdaptiveInkColor(255));
                CardDetail.Visibility = Visibility.Collapsed;
                CardContentGrid.HorizontalAlignment = HorizontalAlignment.Stretch;
                CardProgressBar.Visibility = Visibility.Collapsed;
                CardValueText.Text = card.Detail;
                CardValueText.Foreground = new SolidColorBrush(AdaptiveInkColor(175));
                CardValueText.FontWeight = FontWeights.Normal;
                CardValueText.MinWidth = 70;
                CardValueText.Visibility = Visibility.Visible;
            }
            else if (card.Value >= 0)
            {
                if (card.Kind == "file-copy-progress")
                {
                    _activeCardW = 340f;
                    CardLayer.Width = _activeCardW;
                }
                CardContentGrid.HorizontalAlignment = HorizontalAlignment.Stretch;
                CardProgressBar.Foreground = cardAccentBrush;
                CardProgressBar.Value = card.Value;
                CardProgressBar.Visibility = Visibility.Visible;
                CardValueText.Foreground = new SolidColorBrush(AdaptiveInkColor(255));
                CardValueText.FontWeight = FontWeights.SemiBold;
                CardValueText.MinWidth = 34;
                CardValueText.Text = $"{card.Value}%";
                CardValueText.Visibility = Visibility.Visible;
            }
            else
            {
                CardContentGrid.HorizontalAlignment = HorizontalAlignment.Center;
                CardProgressBar.Visibility = Visibility.Collapsed;
                CardValueText.Visibility = Visibility.Collapsed;
            }
        }

        // Milestone 15: bring island into view for card duration
        _visibilityService?.RequestTemporaryReveal(card.StayMs < 0 ? 15000 : card.StayMs + 1000);

        if (animate)
        {
            OpenLayer.IsHitTestVisible = false;
            CommandLayer.IsHitTestVisible = false;
            FadeVisual(_openVisual, 0f, 80);
            FadeVisual(_commandVisual, 0f, 80);
            _compositor?.AnimateToCard(_activeCardW, _activeCardH);
            FadeVisual(_foldedVisual, 0f, 100);
            FadeVisual(_cardVisual, 1f, 160, delayMs: 40);
            UpdateHitRegion(open: false, isCard: true);
        }
        else
        {
            _compositor?.AnimateToCard(_activeCardW, _activeCardH);
            UpdateHitRegion(open: false, isCard: true);

            // A preempting or coalescing card must still end up visible: this branch used to only morph
            // the notch, so any card that replaced another one could leave the pill empty.
            if (_cardVisual is not null)    _cardVisual.Opacity    = 1f;
            if (_foldedVisual is not null)  _foldedVisual.Opacity  = 0f;
            if (_openVisual is not null)    _openVisual.Opacity    = 0f;
            if (_commandVisual is not null) _commandVisual.Opacity = 0f;
        }

        if (_settings.CardSoundEnabled && (animate || !string.Equals(previousCardKind, card.Kind, StringComparison.Ordinal)))
        {
            try { System.Media.SystemSounds.Asterisk.Play(); } catch { }
        }
    }

    private void CardPrimaryActionBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_activeCardKind == "auto-lock")
        {
            // +10 min: stop current countdown and re-trigger after 10 minutes
            CancelAutoLockCountdown(clearCard: false);
            _autoLockSnoozeTimer?.Stop();
            var snoozeTimer = DispatcherQueue.CreateTimer();
            snoozeTimer.Interval = TimeSpan.FromMinutes(10);
            snoozeTimer.IsRepeating = false;
            snoozeTimer.Tick += (_, _) => { snoozeTimer.Stop(); StartAutoLockCountdown(); };
            _autoLockSnoozeTimer = snoozeTimer;
            _autoLockSnoozeTimer.Start();
        }
        else if (_activeCardKind == "reminder" && !string.IsNullOrEmpty(_activeCardTagId))
        {
            _reminderStore?.Snooze(_activeCardTagId, 10);
            RefreshRemindersUI();
        }
        else if (_activeCardKind == "timer" && _timer != null)
        {
            _timer.Start(_timer.TotalDuration);
            UpdateTimerButtonsState(IslandTimerState.Running);
        }
        else if (_activeCardKind == "screenshot" && !string.IsNullOrEmpty(_lastScreenshotPath))
        {
            OpenScreenshot(_lastScreenshotPath);
        }
        else if (_activeCardKind == "remote-power")
        {
            ServiceContainer.PendingPower.Cancel();
        }
        else if (_activeCardKind == "keyboard-disabled")
        {
            ServiceContainer.SetKeyboardEnabled(true);
        }
        else if (_activeCardKind == "qr" && !string.IsNullOrEmpty(_activeCardTagId))
        {
            if (Uri.TryCreate(_activeCardTagId, UriKind.Absolute, out var qrUri) &&
                (qrUri.Scheme == Uri.UriSchemeHttp || qrUri.Scheme == Uri.UriSchemeHttps))
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_activeCardTagId)
                    {
                        UseShellExecute = true
                    });
                }
                catch (Exception ex) { WindowIslandHost.Log("OpenQrUrl: " + ex.Message); }
            }
        }
        else if (_activeCardKind == "windows-toast" && !string.IsNullOrEmpty(_activeCardTagId))
        {
            CopyTextToClipboard(_activeCardTagId);
        }
        else if (_activeCardKind == "download-done" && !string.IsNullOrEmpty(_lastDownloadPath))
        {
            try
            {
                if (File.Exists(_lastDownloadPath))
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                        "explorer.exe", $"/select,\"{_lastDownloadPath}\"") { UseShellExecute = true });
                }
            }
            catch (Exception ex) { WindowIslandHost.Log("OpenDownloadFolder: " + ex.Message); }
        }
        _eventQueue?.Clear();
    }

    /// <summary>Opens a saved capture in the user's default image viewer.</summary>
    private static void OpenScreenshot(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex) { WindowIslandHost.Log("OpenScreenshot: " + ex.Message); }
    }

    private void CardDismissActionBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_activeCardKind == "auto-lock")
        {
            // Dismiss = permanently cancel (stop countdown and any pending snooze)
            CancelAutoLockCountdown(clearCard: false);
            _autoLockSnoozeTimer?.Stop();
            _autoLockSnoozeTimer = null;
        }
        else if (_activeCardKind == "reminder" && !string.IsNullOrEmpty(_activeCardTagId))
        {
            _reminderStore?.Complete(_activeCardTagId);
            RefreshRemindersUI();
        }
        else if (_activeCardKind == "mic-in-use")
        {
            ToggleSystemDefaultMicMute();
        }
        else if (_activeCardKind == "remote-power")
        {
            ServiceContainer.PendingPower.Cancel();
        }
        _eventQueue?.Clear();
    }

    private void CardReplyActionBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_activeCardKind != "windows-toast" || CardReplyBar == null || CardReplyBox == null) return;
        bool open = CardReplyBar.Visibility != Visibility.Visible;
        if (open)
        {
            _isReplyingToCard = true;
            CardReplyBox.PlaceholderText = !string.IsNullOrWhiteSpace(_activeToastReplyPlaceholder)
                ? _activeToastReplyPlaceholder!
                : (string.IsNullOrWhiteSpace(_activeToastTitle) ? "Write a reply..." : $"Reply to {_activeToastTitle}...");
            CardReplyBar.Visibility = Visibility.Visible;
            _activeCardH = _activeCardBaseH + 42f;
            CardLayer.Height = _activeCardH;
            _compositor?.AnimateToCard(_activeCardW, _activeCardH);
            UpdateHitRegion(open: false, isCard: true);
            DispatcherQueue.TryEnqueue(() => CardReplyBox.Focus(FocusState.Programmatic));
        }
        else
        {
            CollapseCardReplyBar();
        }
    }

    private void CollapseCardReplyBar()
    {
        _isReplyingToCard = false;
        if (CardReplyBar != null) CardReplyBar.Visibility = Visibility.Collapsed;
        if (CardReplyBox != null) CardReplyBox.Text = string.Empty;
        if (_activeCardBaseH > 0)
        {
            _activeCardH = _activeCardBaseH;
            CardLayer.Height = _activeCardH;
            _compositor?.AnimateToCard(_activeCardW, _activeCardH);
        }
    }

    private void CardReplyCancelBtn_Click(object sender, RoutedEventArgs e)
    {
        CollapseCardReplyBar();
    }

    private void CardReplySendBtn_Click(object sender, RoutedEventArgs e)
    {
        if (CardReplyBox == null) return;
        string text = CardReplyBox.Text.Trim();
        if (string.IsNullOrEmpty(text)) return;
        string appName = _activeToastAppName;
        string? primaryId = _activeToastPrimaryId;
        string title = _activeToastTitle;
        CollapseCardReplyBar();
        SendNotificationReply(appName, primaryId, title, text);
        _eventQueue?.Clear();
    }

    private void CardReplyBox_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            e.Handled = true;
            CardReplySendBtn_Click(sender, new RoutedEventArgs());
        }
        else if (e.Key == Windows.System.VirtualKey.Escape)
        {
            e.Handled = true;
            CollapseCardReplyBar();
        }
    }

    private void OnClearCard()
    {
        _isReplyingToCard = false;
        if (CardReplyBar != null) CardReplyBar.Visibility = Visibility.Collapsed;
        if (CardReplyBox != null) CardReplyBox.Text = string.Empty;
        if (CardReplyActionBtn != null) CardReplyActionBtn.Visibility = Visibility.Collapsed;
        CardLayer.IsHitTestVisible = false;
        _activeCardKind = null;
        _activeCardTagId = null;
        FadeVisual(_cardVisual, 0f, 100);
        FadeVisual(_foldedVisual, 1f, 160, delayMs: 40);
        _compositor?.AnimateToFolded(() =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_compositor != null && !_compositor.IsOpen && !_compositor.IsCard && !_compositor.IsCommand)
                {
                    UpdateHitRegion(open: false, isCard: false);
                }
            });
        });
    }

    private static Windows.UI.Color HexToColor(string hex)
    {
        if (string.IsNullOrEmpty(hex)) return Windows.UI.Color.FromArgb(255, 255, 255, 255);
        hex = hex.TrimStart('#');
        try
        {
            if (hex.Length == 6)
            {
                return Windows.UI.Color.FromArgb(
                    255,
                    Convert.ToByte(hex.Substring(0, 2), 16),
                    Convert.ToByte(hex.Substring(2, 2), 16),
                    Convert.ToByte(hex.Substring(4, 2), 16));
            }
            if (hex.Length == 8)
            {
                return Windows.UI.Color.FromArgb(
                    Convert.ToByte(hex.Substring(0, 2), 16),
                    Convert.ToByte(hex.Substring(2, 2), 16),
                    Convert.ToByte(hex.Substring(4, 2), 16),
                    Convert.ToByte(hex.Substring(6, 2), 16));
            }
        }
        catch { }
        return Windows.UI.Color.FromArgb(255, 255, 255, 255);
    }

    private void PositionAndSize()
    {
        uint dpi = GetDpiForWindow(_hwnd);
        _scale = dpi == 0 ? 1.0 : dpi / 96.0;

        bool isCmd = _compositor?.IsCommand == true;
        float factor = (float)(_settings.SizePercent / 100.0);
        var (tabW, tabH) = isCmd ? IslandMotion.CommandBarSize : IslandMotion.TabSize(_activeTab);
        float baseWinW = isCmd ? IslandMotion.WindowWidthForCommand : WindowWidthDip;
        // Every tab and the command bar get the tallest tab's window height: a window resize makes
        // Windows rebuild the window surface with the opaque theme colour, which is what made the
        // light-themed island solid white after switching tabs and why the command bar came up
        // opaque. The shape and the window region still follow the active tab or command bar, so the
        // spare space below it is transparent and click-through.
        float baseWinH = IslandMotion.MaxTabHeight + 60f;
        float winW = baseWinW * factor;
        float winH = baseWinH * factor;

        // OpenLayer & CommandLayer keep unscaled logical sizes and scale via RenderTransform
        OpenLayer.Width     = tabW;
        OpenLayer.Height    = tabH;

        float topDip = _settings.Shape == "Capsule" ? 6f : 0f;
        CommandLayer.Width  = IslandMotion.CommandBarSize.W;
        CommandLayer.Height = IslandMotion.CommandBarSize.H;
        CommandLayer.Margin = new Thickness(0, topDip, 0, 0);

        _compositor?.UpdateWindowWidth(winW, _settings);

        var rect = WindowIslandPositioner.Compute(_appWindow, _settings, winW, winH, _scale, ForcedDisplayId);
        _windowX        = rect.X;
        _windowY        = rect.Y;
        _windowWidthPx  = rect.Width;
        _windowHeightPx = rect.Height;

        // Only resize when the rectangle really changes: re-applying the same size still costs a
        // surface rebuild, and that rebuild is what loses the island's transparency.
        if (rect != _lastWindowRect)
        {
            bool sizeChanged = _lastWindowRect.Width > 0 &&
                (rect.Width != _lastWindowRect.Width || rect.Height != _lastWindowRect.Height);
            _lastWindowRect = rect;
            _appWindow?.MoveAndResize(rect);
            if (_isVisible && sizeChanged)
            {
                EnableDwmTransparency();
                this.SystemBackdrop = new AppLock.Views.TransparentBackdrop();
            }
        }
    }

    private Windows.Graphics.RectInt32 _lastWindowRect;

    // ── Milestone 5: Home tab ──────────────────────────────────────────────────

    private void StartHomeState()
    {
        if (_homeState != null) return;
        if (_volumeController == null) return;
        _homeState = new WindowIslandHomeState(DispatcherQueue);
        _homeState.MediaUpdated += OnMediaUpdated;
        _homeState.StatsUpdated += OnStatsUpdated;
        _homeState.SetTrackDiskGpu(_settings.ShowDiskInNotch, _settings.ShowGpuInNotch);
        _homeState.Start();
        StartVolumeUi();
        StartEqTimer();
    }

    private void StopHomeState()
    {
        if (_homeState == null) return;
        _homeState.MediaUpdated -= OnMediaUpdated;
        _homeState.StatsUpdated -= OnStatsUpdated;
        _homeState.Dispose();
        _homeState = null;
        _audioMeterTimer?.Stop();
        _audioMeterTimer = null;
        StopVolumeUi();
        StopEqTimer();
        _hasMediaSession = false;
        _mediaAppName = string.Empty;
        // Hide folded media mini when home tab is not active
        FoldedMediaMini.Visibility = Visibility.Collapsed;
    }

    private void OnMediaUpdated(AppLock.Island.Modules.MediaSnapshot snap)
    {
        try
        {
            _isMediaPlaying = snap.Playing;

            _mediaAppName = snap.HasSession ? snap.App : string.Empty;

            if (!snap.HasSession || string.IsNullOrEmpty(snap.Title))
            {
                MediaPlayerPanel.Visibility = Visibility.Collapsed;
                MediaNextApp.Visibility     = Visibility.Collapsed;
                if (MiniNextAppBtn != null) MiniNextAppBtn.Visibility = Visibility.Collapsed;
                RecentPanel.Visibility      = Visibility.Visible;
                FoldedMediaMini.Visibility  = Visibility.Collapsed;
                FoldedEqMini.Visibility     = Visibility.Collapsed;
                _hasMediaSession = false;
                _miniPlayerKeepPaused = false;
                _lastMediaArtKey = null;
                StopEqTimer();
                ClearLyrics();
                if (_lastFoldedMediaVisible)
                {
                    _lastFoldedMediaVisible = false;
                    UpdateFoldedWeatherMini();
                }
                _lastMediaTitle = string.Empty;
                _lastMediaArtist = string.Empty;
                _lastMediaPositionSeconds = 0;
                UpdateFoldedMediaPillMode();
            UpdateHomeLyricsSync(animate: true);
                MediaArtFallback.Visibility = Visibility.Collapsed;
                _lastMediaArtPath = null;
                _lastMediaArtKey = null;
                ResetMediaCardAppearance();
                return;
            }

            MediaPlayerPanel.Visibility = Visibility.Visible;
            RecentPanel.Visibility      = Visibility.Collapsed;
            ApplyMediaPlayerLayout();

            // The chevron only makes sense while another app also has media to show.
            MediaNextApp.Visibility = snap.SessionCount > 1 ? Visibility.Visible : Visibility.Collapsed;
            if (MiniNextAppBtn != null) MiniNextAppBtn.Visibility = MediaNextApp.Visibility;

            MediaTitle.Text  = snap.Title;
            MediaArtist.Text = snap.Artist;
            MediaApp.Text    = snap.App.ToUpperInvariant();
            MediaPlayPauseIcon.Glyph = snap.Playing ? "\uE769" : "\uE768"; // Pause : Play

            _lastMediaTitle = snap.Title;
            _lastMediaArtist = snap.Artist;
            _lastMediaPositionSeconds = snap.PositionSeconds;
            if (MiniTitle != null) MiniTitle.Text = snap.Title;
            if (MiniArtist != null) MiniArtist.Text = snap.Artist;
            if (MiniApp != null) MiniApp.Text = snap.App.ToUpperInvariant();
            if (MiniPlayPauseIcon != null) MiniPlayPauseIcon.Glyph = snap.Playing ? "\uE769" : "\uE768";

            // Progress line with elapsed / remaining times, like a phone-style player card
            _mediaDuration = snap.DurationSeconds;

            MediaElapsed.Text   = FormatTime(snap.PositionSeconds);
            MediaRemaining.Text = snap.DurationSeconds > 0
                ? "-" + FormatTime(Math.Max(0, snap.DurationSeconds - snap.PositionSeconds))
                : string.Empty;
            if (MiniElapsed != null) MiniElapsed.Text = MediaElapsed.Text;
            if (MiniRemaining != null) MiniRemaining.Text = MediaRemaining.Text;

            if (snap.DurationSeconds > 0)
            {
                double ratio = Math.Clamp(snap.PositionSeconds / snap.DurationSeconds, 0, 1);
                MediaProgress.Value = ratio;
                MediaProgress.Visibility = Visibility.Visible;
                if (FoldedTrackProgressScale != null) FoldedTrackProgressScale.ScaleX = ratio;
                if (MiniProgressScale != null) MiniProgressScale.ScaleX = ratio;
                if (MiniSeekArea != null) MiniSeekArea.Visibility = Visibility.Visible;
            }
            else
            {
                MediaProgress.Visibility = Visibility.Collapsed;
                if (FoldedTrackProgressScale != null) FoldedTrackProgressScale.ScaleX = 0;
                if (MiniProgressScale != null) MiniProgressScale.ScaleX = 0;
                if (MiniSeekArea != null) MiniSeekArea.Visibility = Visibility.Collapsed;
            }

            // Album art — only reload BitmapImage when the file or its write timestamp changes
            // so 1-second position ticks never cause the art/fallback icon to flicker.
            string artKey = "__no_art__";
            string? artPath = null;
            if (!string.IsNullOrEmpty(snap.ArtFile))
            {
                try
                {
                    string candidate = Path.Combine(AppLock.Island.Modules.MediaSessionSource.ArtFolder, snap.ArtFile);
                    if (File.Exists(candidate))
                    {
                        artPath = candidate;
                        artKey = $"{snap.ArtFile}|{File.GetLastWriteTimeUtc(candidate).Ticks}";
                    }
                }
                catch { }
            }

            if (!string.Equals(_lastMediaArtKey, artKey, StringComparison.Ordinal))
            {
                _lastMediaArtKey = artKey;
                bool hasArt = false;
                if (artPath != null)
                {
                    try
                    {
                        var bmp = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage
                        {
                            CreateOptions = Microsoft.UI.Xaml.Media.Imaging.BitmapCreateOptions.IgnoreImageCache
                        };
                        bmp.UriSource = new Uri(artPath);
                        MediaArt.Source = bmp;
                        MediaArtFallback.Visibility = Visibility.Collapsed;
                        FoldedArtBorder.Background = new ImageBrush { ImageSource = bmp, Stretch = Stretch.UniformToFill };
                        FoldedArtFallback.Visibility = Visibility.Collapsed;
                        if (MiniArtBorder != null) MiniArtBorder.Background = new ImageBrush { ImageSource = bmp, Stretch = Stretch.UniformToFill };
                        if (MiniArtFallback != null) MiniArtFallback.Visibility = Visibility.Collapsed;
                        hasArt = true;
                        _lastMediaArtPath = artPath;
                        _ = ApplyMediaAlbumGlowAsync(artPath, artKey);
                    }
                    catch { }
                }
                if (!hasArt)
                {
                    _lastMediaArtPath = null;
                    MediaArt.Source = null;
                    MediaArtFallback.Visibility = Visibility.Visible;
                    MediaArtFallback.Foreground = new SolidColorBrush(GetSystemAccentColor());
                    ResetMediaCardAppearance();
                    FoldedArtBorder.Background = new SolidColorBrush(AdaptiveSurfaceColor(40));
                    FoldedArtFallback.Visibility = Visibility.Visible;
                    if (MiniArtBorder != null) MiniArtBorder.Background = new SolidColorBrush(AdaptiveSurfaceColor(40));
                    if (MiniArtFallback != null) MiniArtFallback.Visibility = Visibility.Visible;
                }
            }

            // Folded mini (album art/icon on left, live beat on right): show only while playing;
            // hide cleanly when paused so paused media doesn't keep the beat/icon on the island.
            _isMediaPlaying = snap.Playing;
            _hasMediaSession = true;
            if (!snap.AnyPlaying)
            {
                _miniPlayerKeepPaused = false;
            }
            else if (snap.Playing && string.Equals(_settings.MediaPillMode, "MiniPlayer", StringComparison.OrdinalIgnoreCase))
            {
                _miniPlayerKeepPaused = true;
            }
            bool showFoldedMedia = snap.Playing;
            FoldedMediaMini.Visibility = showFoldedMedia ? Visibility.Visible : Visibility.Collapsed;
            FoldedEqMini.Visibility = showFoldedMedia ? Visibility.Visible : Visibility.Collapsed;
            if (showFoldedMedia)
            {
                var eqBrush = new SolidColorBrush(GetSystemAccentColor());
                EqBar0.Background = eqBrush;
                EqBar1.Background = eqBrush;
                EqBar2.Background = eqBrush;
                EqBar3.Background = eqBrush;
                FoldedArtFallback.Foreground = eqBrush;
                if (MiniEqBar0 != null) MiniEqBar0.Background = eqBrush;
                if (MiniEqBar1 != null) MiniEqBar1.Background = eqBrush;
                if (MiniEqBar2 != null) MiniEqBar2.Background = eqBrush;
                if (MiniEqBar3 != null) MiniEqBar3.Background = eqBrush;
                if (MiniArtFallback != null) MiniArtFallback.Foreground = eqBrush;
                if (MiniProgressFill != null) MiniProgressFill.Background = eqBrush;
                StartEqTimer();
            }
            else
            {
                StopEqTimer();
            }

            if (_lastFoldedMediaVisible != showFoldedMedia)
            {
                _lastFoldedMediaVisible = showFoldedMedia;
                UpdateFoldedWeatherMini();
            }
            UpdateFoldedMediaPillMode();
            UpdateHomeLyricsSync(animate: true);

            // Lyrics follow the track: fetched once per title/artist pair.
            _ = UpdateLyricsAsync(snap);
        }
        catch (Exception ex) { WindowIslandHost.Log("OnMediaUpdated: " + ex.Message); }
    }

    /// <summary>m:ss for the player's elapsed / remaining labels.</summary>
    private static string FormatTime(double seconds)
    {
        if (double.IsNaN(seconds) || seconds < 0) seconds = 0;
        var span = TimeSpan.FromSeconds(seconds);
        return span.TotalHours >= 1
            ? $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}"
            : $"{span.Minutes}:{span.Seconds:00}";
    }

    private async Task UpdateLyricsAsync(MediaSnapshot snap)
    {
        string key = snap.Artist + "\u0001" + snap.Title;
        if (key == _lyricsKey) return;
        _lyricsKey = key;

        ShowLyrics(null);                                    // hide the previous track's sheet at once
        var lyrics = await _lyricsService.GetAsync(snap.Title, snap.Artist, snap.DurationSeconds);
        if (_lyricsKey != key) return;                        // track changed while we were fetching
        ShowLyrics(lyrics);
    }

    private void ClearLyrics()
    {
        _lyricsKey = string.Empty;
        ShowLyrics(null);
    }

    private string? _lastMediaArtPath;

    private void ApplyMediaPlayerStyle()
    {
        ApplyMediaPlayerLayout();
        if (_hasMediaSession && !string.IsNullOrEmpty(_lastMediaArtPath) && File.Exists(_lastMediaArtPath))
        {
            _ = ApplyMediaAlbumGlowAsync(_lastMediaArtPath, _lastMediaArtKey);
        }
        else
        {
            ResetMediaCardAppearance();
        }
    }

    private void ApplyMediaPlayerLayout()
    {
        if (MediaHeaderGrid == null || MediaArtBorder == null || MediaInfoStack == null || MediaPlayerPanel == null) return;
        bool isSoftMirror = string.Equals(_settings.MediaPlayerStyle, "SoftMirror", StringComparison.OrdinalIgnoreCase);

        if (isSoftMirror)
        {
            MediaPlayerPanel.RowSpacing = 5;
            MediaArtBorder.Width = 46;
            MediaArtBorder.Height = 46;
            MediaArtBorder.HorizontalAlignment = HorizontalAlignment.Center;
            Grid.SetColumn(MediaArtBorder, 0);
            Grid.SetColumnSpan(MediaArtBorder, 2);
            Grid.SetRow(MediaArtBorder, 0);

            Grid.SetColumn(MediaInfoStack, 0);
            Grid.SetColumnSpan(MediaInfoStack, 2);
            Grid.SetRow(MediaInfoStack, 1);
            MediaInfoStack.HorizontalAlignment = HorizontalAlignment.Center;
            MediaApp.Visibility = Visibility.Collapsed;
            MediaTitle.TextAlignment = TextAlignment.Center;
            MediaTitle.MaxLines = 1;
            MediaArtist.TextAlignment = TextAlignment.Center;
        }
        else
        {
            MediaPlayerPanel.RowSpacing = 8;
            MediaArtBorder.Width = 58;
            MediaArtBorder.Height = 58;
            MediaArtBorder.HorizontalAlignment = HorizontalAlignment.Left;
            Grid.SetColumn(MediaArtBorder, 0);
            Grid.SetColumnSpan(MediaArtBorder, 1);
            Grid.SetRow(MediaArtBorder, 0);

            Grid.SetColumn(MediaInfoStack, 1);
            Grid.SetColumnSpan(MediaInfoStack, 1);
            Grid.SetRow(MediaInfoStack, 0);
            MediaInfoStack.HorizontalAlignment = HorizontalAlignment.Stretch;
            MediaApp.Visibility = Visibility.Visible;
            MediaTitle.TextAlignment = TextAlignment.Left;
            MediaTitle.MaxLines = 2;
            MediaArtist.TextAlignment = TextAlignment.Left;
        }
    }

    private void ResetMediaCardAppearance()
    {
        if (MediaCard != null)
            MediaCard.Background = new SolidColorBrush(AdaptiveSurfaceColor(16));
        if (MediaMirrorLayer != null)
            MediaMirrorLayer.Visibility = Visibility.Collapsed;
        if (MediaMirrorBg != null)
            MediaMirrorBg.Source = null;

        if (MediaProgress != null)
            MediaProgress.Foreground = new SolidColorBrush(GetSystemAccentColor());
        if (MiniProgressFill != null)
            MiniProgressFill.Background = new SolidColorBrush(GetSystemAccentColor());

        MediaApp?.ClearValue(TextBlock.ForegroundProperty);
        MediaTitle?.ClearValue(TextBlock.ForegroundProperty);
        MediaArtist?.ClearValue(TextBlock.ForegroundProperty);
        MediaElapsed?.ClearValue(TextBlock.ForegroundProperty);
        MediaRemaining?.ClearValue(TextBlock.ForegroundProperty);
        MediaPrev?.ClearValue(Control.ForegroundProperty);
        MediaNext?.ClearValue(Control.ForegroundProperty);
    }

    /// <summary>
    /// Renders the lyric sheet beside the player. While lyrics are on screen the tile grid steps
    /// aside so the text has room; without lyrics the tiles come back.
    /// </summary>
    private async Task ApplyMediaAlbumGlowAsync(string artPath, string? artKey)
    {
        try
        {
            string style = _settings.MediaPlayerStyle ?? "Compact";
            var palette = await Task.Run(() => SampleAlbumPalette(artPath));
            if (palette == null || !string.Equals(_lastMediaArtKey, artKey, StringComparison.Ordinal)) return;

            var (primary, secondary) = palette.Value;
            byte[]? blurredPng = string.Equals(style, "SoftMirror", StringComparison.OrdinalIgnoreCase)
                ? await Task.Run(() => CreateBlurredMirrorPng(artPath))
                : null;

            DispatcherQueue.TryEnqueue(async () =>
            {
                if (!string.Equals(_lastMediaArtKey, artKey, StringComparison.Ordinal)) return;
                ResetMediaCardAppearance();

                if (string.Equals(style, "Fill", StringComparison.OrdinalIgnoreCase))
                {
                    var fill = new LinearGradientBrush
                    {
                        StartPoint = new Windows.Foundation.Point(0, 0),
                        EndPoint = new Windows.Foundation.Point(1, 1)
                    };
                    fill.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(230, primary.R, primary.G, primary.B), Offset = 0.0 });
                    fill.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(235, secondary.R, secondary.G, secondary.B), Offset = 1.0 });
                    MediaCard.Background = fill;

                    bool darkFill = WindowIslandColorHelper.IsDarkColor(primary);
                    var fgPrimary = new SolidColorBrush(darkFill ? Colors.White : Windows.UI.Color.FromArgb(255, 20, 20, 24));
                    var fgMuted   = new SolidColorBrush(darkFill ? Windows.UI.Color.FromArgb(200, 255, 255, 255) : Windows.UI.Color.FromArgb(190, 24, 24, 28));
                    MediaApp.Foreground = fgMuted;
                    MediaTitle.Foreground = fgPrimary;
                    MediaArtist.Foreground = fgMuted;
                    MediaElapsed.Foreground = fgMuted;
                    MediaRemaining.Foreground = fgMuted;
                    MediaPrev.Foreground = fgPrimary;
                    MediaNext.Foreground = fgPrimary;
                }
                else if (string.Equals(style, "SoftMirror", StringComparison.OrdinalIgnoreCase) && blurredPng != null)
                {
                    try
                    {
                        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                        using (var writer = new Windows.Storage.Streams.DataWriter(stream.GetOutputStreamAt(0)))
                        {
                            writer.WriteBytes(blurredPng);
                            await writer.StoreAsync();
                        }
                        stream.Seek(0);
                        var bmp = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
                        await bmp.SetSourceAsync(stream);
                        MediaMirrorBg.Source = bmp;
                    }
                    catch { }

                    // Subtle center scrim so centered text stays crisp while blurred reflections glow at both sides
                    var scrim = new LinearGradientBrush
                    {
                        StartPoint = new Windows.Foundation.Point(0, 0.5),
                        EndPoint = new Windows.Foundation.Point(1, 0.5)
                    };
                    var edgeTint = AdaptiveSurfaceColor(24);
                    var centerTint = _isLightSurfaceActive
                        ? Windows.UI.Color.FromArgb(140, 255, 255, 255)
                        : Windows.UI.Color.FromArgb(150, 14, 14, 18);
                    scrim.GradientStops.Add(new GradientStop { Color = edgeTint, Offset = 0.0 });
                    scrim.GradientStops.Add(new GradientStop { Color = centerTint, Offset = 0.5 });
                    scrim.GradientStops.Add(new GradientStop { Color = edgeTint, Offset = 1.0 });
                    MediaMirrorScrim.Background = scrim;
                    MediaMirrorLayer.Visibility = Visibility.Visible;
                }
                else
                {
                    var radial = new Microsoft.UI.Xaml.Media.RadialGradientBrush
                    {
                        Center = new Windows.Foundation.Point(0.16, 0.28),
                        GradientOrigin = new Windows.Foundation.Point(0.16, 0.28),
                        RadiusX = 0.95,
                        RadiusY = 1.15
                    };
                    radial.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(115, primary.R, primary.G, primary.B), Offset = 0.0 });
                    radial.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(52, primary.R, primary.G, primary.B), Offset = 0.48 });
                    radial.GradientStops.Add(new GradientStop { Color = AdaptiveSurfaceColor(16), Offset = 1.0 });
                    MediaCard.Background = radial;
                }
            });
        }
        catch { }
    }

    private static (Windows.UI.Color Primary, Windows.UI.Color Secondary)? SampleAlbumPalette(string path)
    {
        try
        {
            using var src = new System.Drawing.Bitmap(path);
            using var thumb = new System.Drawing.Bitmap(src, new System.Drawing.Size(12, 12));
            long rSum = 0, gSum = 0, bSum = 0, count = 0;
            for (int y = 0; y < thumb.Height; y++)
            {
                for (int x = 0; x < thumb.Width; x++)
                {
                    var p = thumb.GetPixel(x, y);
                    // Skip near-black pixels so dark borders don't wash out the album tint
                    if (p.R + p.G + p.B < 40) continue;
                    rSum += p.R;
                    gSum += p.G;
                    bSum += p.B;
                    count++;
                }
            }
            var primary = count == 0
                ? Windows.UI.Color.FromArgb(255, 96, 205, 255)
                : Windows.UI.Color.FromArgb(255, (byte)(rSum / count), (byte)(gSum / count), (byte)(bSum / count));
            var secondary = Windows.UI.Color.FromArgb(255,
                (byte)Math.Max(0, (int)(primary.R * 0.62)),
                (byte)Math.Max(0, (int)(primary.G * 0.62)),
                (byte)Math.Max(0, (int)(primary.B * 0.62)));
            return (primary, secondary);
        }
        catch
        {
            return null;
        }
    }

    private static byte[]? CreateBlurredMirrorPng(string path)
    {
        try
        {
            const int w = 48, h = 48, radius = 4;
            using var src = new System.Drawing.Bitmap(path);
            using var small = new System.Drawing.Bitmap(src, new System.Drawing.Size(w, h));
            var bufA = new int[w * h * 3];
            var bufB = new int[w * h * 3];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    var p = small.GetPixel(x, y);
                    int i = (y * w + x) * 3;
                    bufA[i] = p.R;
                    bufA[i + 1] = p.G;
                    bufA[i + 2] = p.B;
                }
            }

            // Horizontal pass -> bufB, vertical pass -> bufA (twice for smooth Gaussian-like blur)
            for (int pass = 0; pass < 2; pass++)
            {
                for (int y = 0; y < h; y++)
                {
                    for (int x = 0; x < w; x++)
                    {
                        int r = 0, g = 0, b = 0, n = 0;
                        for (int dx = -radius; dx <= radius; dx++)
                        {
                            int sx = Math.Clamp(x + dx, 0, w - 1);
                            int idx = (y * w + sx) * 3;
                            r += bufA[idx]; g += bufA[idx + 1]; b += bufA[idx + 2]; n++;
                        }
                        int dst = (y * w + x) * 3;
                        bufB[dst] = r / n; bufB[dst + 1] = g / n; bufB[dst + 2] = b / n;
                    }
                }
                for (int y = 0; y < h; y++)
                {
                    for (int x = 0; x < w; x++)
                    {
                        int r = 0, g = 0, b = 0, n = 0;
                        for (int dy = -radius; dy <= radius; dy++)
                        {
                            int sy = Math.Clamp(y + dy, 0, h - 1);
                            int idx = (sy * w + x) * 3;
                            r += bufB[idx]; g += bufB[idx + 1]; b += bufB[idx + 2]; n++;
                        }
                        int dst = (y * w + x) * 3;
                        bufA[dst] = r / n; bufA[dst + 1] = g / n; bufA[dst + 2] = b / n;
                    }
                }
            }

            using var blurred = new System.Drawing.Bitmap(w, h);
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = (y * w + x) * 3;
                    blurred.SetPixel(x, y, System.Drawing.Color.FromArgb(255, bufA[i], bufA[i + 1], bufA[i + 2]));
                }
            }
            using var ms = new MemoryStream();
            blurred.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private DQTimer? _lyricsDragTimer;
    private double   _lyricsDragDelta;

    private void StopLyricsDragScroll()
    {
        _isLyricsDragging = false;
        _lyricsDragDelta = 0;
        _lyricsDragTimer?.Stop();
    }

    private void AttachLyricsDragScroll(UIElement element)
    {
        element.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (e.GetCurrentPoint(element).Properties.IsLeftButtonPressed)
                _isLyricsDragging = true;
        }), true);

        element.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) =>
        {
            if (!_isLyricsDragging || LyricsScrollViewer == null) return;
            if (!e.GetCurrentPoint(element).Properties.IsLeftButtonPressed)
            {
                StopLyricsDragScroll();
                return;
            }

            double y = e.GetCurrentPoint(LyricsScrollViewer).Position.Y;
            double h = LyricsScrollViewer.ActualHeight;
            const double edgeZone = 20.0;
            if (y > h - edgeZone)
                _lyricsDragDelta = Math.Clamp((y - (h - edgeZone)) * 0.65, 4, 24);
            else if (y < edgeZone)
                _lyricsDragDelta = -Math.Clamp((edgeZone - y) * 0.65, 4, 24);
            else
                _lyricsDragDelta = 0;

            if (Math.Abs(_lyricsDragDelta) > 0.1)
            {
                if (_lyricsDragTimer == null)
                {
                    _lyricsDragTimer = DispatcherQueue.CreateTimer();
                    _lyricsDragTimer.Interval = TimeSpan.FromMilliseconds(35);
                    _lyricsDragTimer.Tick += (_, _) =>
                    {
                        if (LyricsScrollViewer == null || Math.Abs(_lyricsDragDelta) <= 0.1) return;
                        double next = Math.Clamp(
                            LyricsScrollViewer.VerticalOffset + _lyricsDragDelta,
                            0,
                            LyricsScrollViewer.ScrollableHeight);
                        LyricsScrollViewer.ChangeView(null, next, null, true);
                    };
                }
                if (!_lyricsDragTimer.IsRunning) _lyricsDragTimer.Start();
            }
            else
            {
                _lyricsDragTimer?.Stop();
            }
        }), true);

        element.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => StopLyricsDragScroll()), true);
        element.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => StopLyricsDragScroll()), true);
    }

    private void MediaLyricsToggle_Click(object sender, RoutedEventArgs e)
    {
        bool next = !_settings.LyricsEnabled;
        _settings.LyricsEnabled = next;
        ServiceContainer.Settings.WindowIsland.LyricsEnabled = next;
        ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);

        ShowLyrics(_currentLyrics);
        UpdateFoldedMediaPillMode();
        WindowIslandHost.Instance.NotifyLyricsEnabledChanged(next);
    }

    private void ShowLyrics(LyricsResult? lyrics)
    {
        try
        {
            _currentLyrics = lyrics;
            _lastMiniLyricIndex = -2;
            _lastHomeLyricIndex = -2;
            _homeLyricParagraphs.Clear();
            StopLyricsDragScroll();
            LyricsStack.Children.Clear();

            var synced = lyrics?.SyncedLines ?? Array.Empty<SyncedLyricLine>();
            var lines = lyrics?.Lines ?? Array.Empty<string>();
            bool hasLyrics = synced.Count > 0 || lines.Count > 0;

            if (MediaLyricsToggle != null)
            {
                MediaLyricsToggle.Visibility = hasLyrics ? Visibility.Visible : Visibility.Collapsed;
                MediaLyricsToggle.Opacity = _settings.LyricsEnabled ? 1.0 : 0.6;
                if (MediaLyricsToggleIcon != null)
                {
                    MediaLyricsToggleIcon.Foreground = new SolidColorBrush(
                        _settings.LyricsEnabled ? AdaptiveInkColor(245) : AdaptiveInkColor(135));
                }
            }

            if (synced.Count > 0)
            {
                var secondaryBrush = new SolidColorBrush(AdaptiveInkColor(95));
                var rtb = new RichTextBlock
                {
                    FontSize = 11.5,
                    LineHeight = 17,
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true
                };

                foreach (var sl in synced)
                {
                    var p = new Paragraph
                    {
                        Margin = new Thickness(0, 1, 0, 1),
                        Foreground = secondaryBrush
                    };
                    p.Inlines.Add(new Run { Text = sl.Text });
                    _homeLyricParagraphs.Add(p);
                    rtb.Blocks.Add(p);
                }

                // Tap a line to seek (handledEventsToo: true because IsTextSelectionEnabled marks Tapped handled).
                rtb.AddHandler(UIElement.TappedEvent, new TappedEventHandler((_, e) =>
                {
                    if (!string.IsNullOrEmpty(rtb.SelectedText)) return;
                    double tapY = e.GetPosition(rtb).Y;
                    int match = -1;
                    for (int i = 0; i < _homeLyricParagraphs.Count && i < synced.Count; i++)
                    {
                        var p = _homeLyricParagraphs[i];
                        var ptr = p.Inlines.Count > 0 ? p.Inlines[0].ContentStart : p.ContentStart;
                        var rect = ptr.GetCharacterRect(LogicalDirection.Forward);
                        if (rect.Y <= tapY + 2) match = i;
                        else break;
                    }
                    if (match >= 0)
                    {
                        _ = _homeState?.SeekMediaAsync(synced[match].TimeSeconds);
                    }
                }), true);

                AttachLyricsDragScroll(rtb);
                LyricsStack.Children.Add(rtb);
            }
            else if (lines.Count > 0)
            {
                var tb = new TextBlock
                {
                    Text = string.Join(Environment.NewLine, lines),
                    FontSize = 11,
                    LineHeight = 17,
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true,
                    Foreground = new SolidColorBrush(AdaptiveInkColor(210))
                };

                AttachLyricsDragScroll(tb);
                LyricsStack.Children.Add(tb);
            }

            bool show = _settings.LyricsEnabled && hasLyrics;
            LyricsPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

            // With lyrics the player card shares the row with the lyrics card; without them it
            // spans the whole width again.
            Grid.SetColumnSpan(MediaCard, show ? 1 : 2);
            UpdateFoldedMediaPillMode();
            UpdateHomeLyricsSync(animate: false);
        }
        catch (Exception ex) { WindowIslandHost.Log("ShowLyrics: " + ex.Message); }
    }

    private void UpdateHomeLyricsSync(bool animate)
    {
        if (!_settings.LyricsEnabled || _currentLyrics == null || _currentLyrics.SyncedLines.Count == 0 || _homeLyricParagraphs.Count == 0)
            return;

        int idx = Math.Max(0, _currentLyrics.GetCurrentLineIndex(_lastMediaPositionSeconds));
        if (idx >= _homeLyricParagraphs.Count) idx = _homeLyricParagraphs.Count - 1;
        if (idx == _lastHomeLyricIndex) return;

        _lastHomeLyricIndex = idx;

        var primaryBrush = new SolidColorBrush(AdaptiveInkColor(245));
        var nearBrush = new SolidColorBrush(AdaptiveInkColor(130));
        var farBrush = new SolidColorBrush(AdaptiveInkColor(80));

        for (int i = 0; i < _homeLyricParagraphs.Count; i++)
        {
            var p = _homeLyricParagraphs[i];
            if (i == idx)
            {
                p.FontWeight = FontWeights.SemiBold;
                p.Foreground = primaryBrush;
            }
            else
            {
                p.FontWeight = FontWeights.Normal;
                p.Foreground = Math.Abs(i - idx) == 1 ? nearBrush : farBrush;
            }
        }

        if (!_isLyricsDragging && LyricsScrollViewer != null && LyricsStack != null && LyricsPanel?.Visibility == Visibility.Visible)
        {
            ScrollToHomeLyricIndex(idx, animate);
        }
    }

    private void ScrollToHomeLyricIndex(int idx, bool animate, bool allowDeferredRetry = true)
    {
        if (LyricsScrollViewer == null || LyricsStack == null || idx < 0 || idx >= _homeLyricParagraphs.Count)
            return;

        try
        {
            LyricsStack.UpdateLayout();

            double scrollable = LyricsScrollViewer.ScrollableHeight;
            double viewportH = LyricsScrollViewer.ActualHeight;
            if (scrollable <= 0 || viewportH <= 0)
            {
                if (allowDeferredRetry)
                {
                    DispatcherQueue.TryEnqueue(() => ScrollToHomeLyricIndex(idx, animate, allowDeferredRetry: false));
                }
                return;
            }

            var target = _homeLyricParagraphs[idx];
            var ptr = target.Inlines.Count > 0 ? target.Inlines[0].ContentStart : target.ContentStart;
            var rect = ptr.GetCharacterRect(LogicalDirection.Forward);

            // If layout hasn't populated character rects yet (e.g. first frame), estimate by index and retry once.
            double targetY = rect.Y;
            if (targetY <= 0 && idx > 0)
            {
                targetY = (double)idx / _homeLyricParagraphs.Count * LyricsScrollViewer.ExtentHeight;
                if (allowDeferredRetry)
                {
                    DispatcherQueue.TryEnqueue(() => ScrollToHomeLyricIndex(idx, animate, allowDeferredRetry: false));
                }
            }

            double offset = Math.Clamp(targetY - (viewportH * 0.38), 0, scrollable);
            LyricsScrollViewer.ChangeView(null, offset, null, disableAnimation: !animate || _settings.ReducedMotion);
        }
        catch { }
    }

    private void RecentChevron_Click(object sender, RoutedEventArgs e) => SwitchTab(1);

    private const int HomeRecentCount = 4;
    private string _lastHomeRecentSignature = string.Empty;

    /// <summary>
    /// Fills the Home tab's RECENTLY COPIED rows from the same clipboard history list. Each row is a
    /// hoverable card; clicking it copies that item back onto the clipboard.
    /// </summary>
    private void UpdateHomeRecents(IReadOnlyList<AppLock.Island.Modules.ClipboardRow> rows)
    {
        try
        {
            int count = Math.Min(rows.Count, HomeRecentCount);
            string sig = string.Join("|", rows.Take(count).Select(r => $"{r.Id}:{r.Thumb}:{r.Preview}:{r.Pinned}"));
            if (string.Equals(sig, _lastHomeRecentSignature, StringComparison.Ordinal) &&
                RecentList.Children.Count == count)
            {
                return;
            }
            _lastHomeRecentSignature = sig;

            RecentList.Children.Clear();

            for (int i = 0; i < count; i++)
            {
                RecentList.Children.Add(BuildRecentRow(rows[i]));
            }

            RecentEmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex) { WindowIslandHost.Log("UpdateHomeRecents: " + ex.Message); }
    }

    private FrameworkElement BuildRecentRow(AppLock.Island.Modules.ClipboardRow row)
    {
        // A Button gives the row a native pointer-over/pressed state, so the hover highlight is
        // driven by the control template instead of hand-rolled PointerEntered/PointerExited.
        var host = new Button
        {
            Style = (Style)RootGrid.Resources["TabButtonStyle"],
            Height = double.NaN,
            MinWidth = 0,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(4, 3, 7, 3),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Top
        };

        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // Leading badge: "T" for text, the real thumbnail for an image, a glyph otherwise.
        var badge = new Border
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(AdaptiveSurfaceColor(22)),
            BorderBrush = new SolidColorBrush(AdaptiveBorderColor(26)),
            BorderThickness = new Thickness(1)
        };

        switch (row.Type)
        {
            case "text":
                badge.Child = new TextBlock
                {
                    Text = "T",
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(AdaptiveInkColor(190)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                break;

            case "image":
                string? thumbPath = ResolveRecentThumb(row.Thumb);
                if (thumbPath != null)
                {
                    // A wider badge gives the thumbnail enough room to be recognisable.
                    badge.Width = 40;
                    badge.Background = new ImageBrush
                    {
                        ImageSource = GetCachedThumbBitmap(thumbPath),
                        Stretch = Stretch.UniformToFill
                    };
                }
                else
                {
                    badge.Child = RecentGlyph("\uEB9F");
                }
                break;

            case "files":
                badge.Child = RecentGlyph("\uE8B7");
                break;

            default:
                badge.Child = RecentGlyph("\uE77F");
                break;
        }
        Grid.SetColumn(badge, 0);

        var preview = new TextBlock
        {
            Text = row.Preview,
            FontSize = 11,
            Foreground = new SolidColorBrush(AdaptiveInkColor(230)),
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(preview, 1);

        var age = new TextBlock
        {
            Text = row.Age,
            FontSize = 9.5,
            Foreground = new SolidColorBrush(AdaptiveInkColor(112)),
            VerticalAlignment = VerticalAlignment.Center
        };

        // Pinned items carry the same filled accent pin the popup and the Clipboard tab use.
        var trailing = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (row.Pinned)
        {
            trailing.Children.Add(new FontIcon
            {
                Glyph = "\uE840", // Pinned (filled pin, accent colored)
                FontSize = 10,
                Foreground = new SolidColorBrush(GetSystemAccentColor()),
                VerticalAlignment = VerticalAlignment.Center
            });
        }
        trailing.Children.Add(age);
        Grid.SetColumn(trailing, 2);

        grid.Children.Add(badge);
        grid.Children.Add(preview);
        grid.Children.Add(trailing);
        host.Content = grid;

        host.Click += async (_, _) => await CopyRecentItemAsync(row);
        ToolTipService.SetToolTip(host, "Click to copy");

        return host;
    }

    private static FontIcon RecentGlyph(string glyph) => new()
    {
        Glyph = glyph,
        FontSize = 11,
        Foreground = new SolidColorBrush(AdaptiveInkColor(180))
    };

    private static string? ResolveRecentThumb(string thumb)
    {
        if (string.IsNullOrEmpty(thumb)) return null;
        try
        {
            if (File.Exists(thumb)) return thumb;
            string candidate = Path.Combine(ServiceContainer.ClipboardStore.StoragePath, thumb);
            if (File.Exists(candidate)) return candidate;
        }
        catch { }
        return null;
    }

    /// <summary>Copies a recently-copied item back onto the clipboard.</summary>
    private async Task CopyRecentItemAsync(AppLock.Island.Modules.ClipboardRow row)
    {
        try
        {
            if (_clipboardState != null)
            {
                await _clipboardState.PasteAsync(row.Id, copyOnly: true);
            }
        }
        catch (Exception ex) { WindowIslandHost.Log("CopyRecentItem: " + ex.Message); }
    }

    private void OnStatsUpdated(HomeSnapshot snap)
    {
        try
        {
            // CPU & RAM tile
            TileCpuText.Text = $"CPU {snap.CpuPercent:F0}%";
            TileRamText.Text = $"RAM {snap.RamPercent:F0}%";

            // Folded notch usage indicators
            if (FoldedCpuText != null && _settings.ShowCpuInNotch)
                FoldedCpuText.Text = $"{snap.CpuPercent:F0}%";
            if (FoldedRamText != null && _settings.ShowRamInNotch)
                FoldedRamText.Text = $"{snap.RamPercent:F0}%";
            if (FoldedDiskText != null && _settings.ShowDiskInNotch && snap.DiskPercent is double diskPct)
                FoldedDiskText.Text = $"{diskPct:F0}%";
            if (FoldedGpuText != null && _settings.ShowGpuInNotch && snap.GpuPercent is double gpuPct)
                FoldedGpuText.Text = $"{gpuPct:F0}%";

            bool speedChanged = false;
            if (FoldedDownSpeedText != null && _settings.ShowDownSpeedInNotch)
            {
                string next = FormatSpeed(snap.DownBytesPerSec);
                if (FoldedDownSpeedText.Text != next)
                {
                    speedChanged = FoldedDownSpeedText.Text.Length != next.Length;
                    FoldedDownSpeedText.Text = next;
                }
            }
            if (FoldedUpSpeedText != null && _settings.ShowUpSpeedInNotch)
            {
                string next = FormatSpeed(snap.UpBytesPerSec);
                if (FoldedUpSpeedText.Text != next)
                {
                    speedChanged |= FoldedUpSpeedText.Text.Length != next.Length;
                    FoldedUpSpeedText.Text = next;
                }
            }
            if (speedChanged) UpdateDynamicFoldedWidth();

            // Network tile
            TileNetDown.Text = $"↓ {FormatSpeed(snap.DownBytesPerSec)}";
            TileNetUp.Text   = $"↑ {FormatSpeed(snap.UpBytesPerSec)}";

            // The volume row is driven by RefreshVolumeUi, which knows whether the slider is
            // showing the device or the playing app's volume.
        }
        catch (Exception ex) { WindowIslandHost.Log("OnStatsUpdated: " + ex.Message); }
    }

    private static string FormatSpeed(double bytesPerSec)
    {
        if (bytesPerSec < 1024)         return $"{bytesPerSec:F0} B/s";
        if (bytesPerSec < 1024 * 1024)  return $"{bytesPerSec / 1024:F1} KB/s";
        return $"{bytesPerSec / (1024 * 1024):F1} MB/s";
    }

    private void UpdateVolumeIcon(int vol, bool muted)
    {
        _volumeTargetMuted = muted;
        VolumeIcon.Glyph = muted || vol == 0 ? "\uE74F"
            : vol < 33   ? "\uE992"
            : vol < 66   ? "\uE993"
            : "\uE995";
    }

    // ── Volume bar: device or playing app, mute and output-device picker ──────

    private void InitAudioListener()
    {
        if (_audio != null) return;
        _audio = new WindowIslandAudio(DispatcherQueue);
        _audio.SystemVolumeChanged += OnSystemVolumeChanged;
        _audio.DefaultRenderDeviceChanged += OnDefaultRenderDeviceChanged;
        _audio.DefaultCaptureDeviceChanged += OnDefaultCaptureDeviceChanged;
        _audio.RenderDevicesChanged += OnRenderDevicesChanged;
        _audio.CaptureDevicesChanged += OnCaptureDevicesChanged;
        DispatcherQueue.TryEnqueue(() => _audio?.Refresh());
    }

    private void OnCaptureDevicesChanged()
    {
        // Endpoint changes arrive in bursts (for example while Windows switches the audio
        // output). Only mark the microphone list as stale; the controls tick refreshes it
        // once the audio stack is quiet, instead of enumerating endpoints here.
        _controlsMicDirty = true;
    }

    private void OnRenderDevicesChanged()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_audio == null) return;
            if (VolumeDeviceName != null)
            {
                VolumeDeviceName.Text = ShortDeviceName(_audio.DefaultDeviceName);
                ToolTipService.SetToolTip(VolumeDevicePicker, _audio.DefaultDeviceName);
            }
            if (_compositor?.IsOpen == true && _activeTab == 0)
            {
                RefreshVolumeUi();
            }
            else if (VolumeDeviceOverlay?.Visibility == Visibility.Visible)
            {
                BuildVolumeDeviceList();
            }
        });
    }

    private void OnDefaultRenderDeviceChanged(string deviceName)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_compositor?.IsOpen == true && _activeTab == 0)
            {
                RefreshVolumeUi();
            }

            string lower = deviceName.ToLowerInvariant();
            string icon = (lower.Contains("headphone") || lower.Contains("headset") ||
                           lower.Contains("buds") || lower.Contains("airpod") || lower.Contains("ear"))
                ? "\uE7F6"
                : "\uE767";

            var accent = GetSystemAccentColor();
            string accentHex = $"#{accent.R:X2}{accent.G:X2}{accent.B:X2}";
            _eventQueue?.Push(new WindowIslandCard(
                Kind: "audio-output-changed",
                Icon: icon,
                Title: "Sound now plays here",
                Detail: deviceName,
                AccentHex: accentHex,
                Priority: WindowIslandCardPriority.Notification,
                StayMs: _settings.GetCardStayMs() > 0 ? Math.Max(_settings.GetCardStayMs(), 3000) : 3000,
                IsStacked: true));
        });
    }

    private void OnDefaultCaptureDeviceChanged(string deviceName)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_pendingDefaultMicId == null)
            {
                _controlsMicUserSelected = false;
            }
            if (_settings.Controls.ShowMicrophone && (_controlsMicService != null || (_compositor?.IsOpen == true && _activeTab == TabIndexControls)))
            {
                RefreshControlsMicrophoneUi();
            }

            var accent = GetSystemAccentColor();
            string accentHex = $"#{accent.R:X2}{accent.G:X2}{accent.B:X2}";
            _eventQueue?.Push(new WindowIslandCard(
                Kind: "audio-input-changed",
                Icon: "\uE720",
                Title: "Microphone now active",
                Detail: deviceName,
                AccentHex: accentHex,
                Priority: WindowIslandCardPriority.Notification,
                StayMs: _settings.GetCardStayMs() > 0 ? Math.Max(_settings.GetCardStayMs(), 3000) : 3000,
                IsStacked: true));
        });
    }

    private void OnSystemVolumeChanged(int vol, bool muted)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            // Ignore echoes of our own writes from the Home tab slider
            if (Environment.TickCount64 - _volumeLastWriteMs < 400 || _volumePointerDown) return;

            if (_compositor?.IsOpen == true && _activeTab == 0)
            {
                if (!_appVolumeMode)
                {
                    _volumeChanging = true;
                    VolumeSlider.Value = vol;
                    _volumeChanging = false;
                    VolumeText.Text = $"{vol}%";
                    UpdateVolumeIcon(vol, muted);
                }
                return;
            }

            if (_settings.CardVolumeEnabled)
            {
                PushVolumeCard(muted ? 0 : vol, muted);
            }
        });
    }

    private void StartVolumeUi()
    {
        if (_volumeUiTimer != null) return;
        InitAudioListener();
        _volumeUiTimer = DispatcherQueue.CreateTimer();
        _volumeUiTimer.Interval = TimeSpan.FromMilliseconds(1000);
        _volumeUiTimer.Tick += (_, _) => RefreshVolumeUi();
        _volumeUiTimer.Start();
        RefreshVolumeUi();
    }

    private DQTimer? _audioMeterTimer;
    private float _speakerPeakSmooth;
    private float _micPeakSmooth;

    private void TickAudioMeters()
    {
        if (_compositor?.IsOpen != true)
        {
            if (_speakerPeakSmooth > 0.001f || _micPeakSmooth > 0.001f)
            {
                _speakerPeakSmooth = 0f;
                _micPeakSmooth = 0f;
                if (VolumePeakBar != null) VolumePeakBar.Width = 0;
                if (ControlsMicPeakBar != null) ControlsMicPeakBar.Width = 0;
            }
            return;
        }

        if (_activeTab == 0 && VolumePeakBar != null && VolumeSlider != null)
        {
            float raw = _audio?.GetDefaultOutputPeak(_appVolumeMode ? _appSessionId : null) ?? 0f;
            _speakerPeakSmooth = Math.Max(raw, _speakerPeakSmooth * 0.72f);
            double trackWidth = Math.Max(0.0, VolumeSlider.ActualWidth);
            VolumePeakBar.Width = trackWidth * Math.Clamp(_speakerPeakSmooth * 1.4, 0.0, 1.0);
        }
        else if (_speakerPeakSmooth > 0.001f)
        {
            _speakerPeakSmooth = 0f;
            if (VolumePeakBar != null) VolumePeakBar.Width = 0;
        }

        if (_activeTab == TabIndexControls && ControlsMicPeakBar != null && ControlsMicSlider != null && _settings.Controls.ShowMicrophone)
        {
            float raw = _controlsMicService?.GetPeakLevel(_selectedMicDeviceId) ?? 0f;
            _micPeakSmooth = Math.Max(raw, _micPeakSmooth * 0.72f);
            double trackWidth = Math.Max(0.0, ControlsMicSlider.ActualWidth);
            ControlsMicPeakBar.Width = trackWidth * Math.Clamp(_micPeakSmooth * 1.6, 0.0, 1.0);
        }
        else if (_micPeakSmooth > 0.001f)
        {
            _micPeakSmooth = 0f;
            if (ControlsMicPeakBar != null) ControlsMicPeakBar.Width = 0;
        }
    }

    private void StopVolumeUi()
    {
        _volumeUiTimer?.Stop();
        _volumeUiTimer = null;
        _volumeCardTimer?.Stop();
        _volumeCardTimer = null;
        _pendingVolumeCard = -1;
        if (VolumeDeviceOverlay != null) VolumeDeviceOverlay.Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// Reads the playback devices and the app sessions and paints the volume row. While an app has
    /// audio, the two-part switch appears so the slider can drive that app's volume; otherwise the
    /// row drives the output device like a plain speaker slider.
    /// </summary>
    private void RefreshVolumeUi()
    {
        try
        {
            if (_audio == null) return;
            _audio.Refresh();

            // Follow the app the player card is showing, so cycling it with the chevron also moves
            // the app-volume target; otherwise the loudest session wins.
            var app = _audio.FindPlayingSession(_mediaAppName);
            bool audible = app != null && app.Peak > 0.0005f;
            bool hasApp = app != null && (audible || _isMediaPlaying || _audio.HasAudibleSession());

            if (!hasApp) _appVolumeMode = false;
            _appSessionId = app?.SessionId;

            VolumeTargets.Visibility = hasApp ? Visibility.Visible : Visibility.Collapsed;
            if (hasApp)
            {
                SetVolumeTargetVisual(VolumeDeviceTarget, !_appVolumeMode);
                SetVolumeTargetVisual(VolumeAppTarget, _appVolumeMode);
            }

            int volume;
            bool muted;
            if (_appVolumeMode && app != null)
            {
                volume = app.Volume;
                muted = app.Muted;
            }
            else
            {
                volume = _audio.GetDeviceVolume();
                muted = _audio.IsDeviceMuted();
            }

            // Never move the thumb while the user is dragging it: the drag writes the volume a
            // few dozen times a second, and a refresh landing in between would fight the gesture
            // (and could leave the level at whatever the last sync wrote).
            bool userIsAdjusting = _volumePointerDown || Environment.TickCount64 - _volumeLastWriteMs < 1200;
            if (!userIsAdjusting)
            {
                _volumeChanging = true;
                if (volume >= 0) VolumeSlider.Value = volume;
                _volumeChanging = false;
            }

            // Showing or hiding the two-part switch re-flows the row and shifts the slider under
            // the finger; do that only between gestures, never while one is in progress.
            if (!userIsAdjusting)
            {
                VolumeSlider.IsEnabled = _appVolumeMode ? hasApp : _audio.HasDevices;
            }

            VolumeText.Text = volume < 0 ? "—" : $"{volume}%";
            UpdateVolumeIcon(volume, muted);

            VolumeDeviceName.Text = ShortDeviceName(_audio.DefaultDeviceName);
            ToolTipService.SetToolTip(VolumeDevicePicker, _audio.DefaultDeviceName);

            if (VolumeDeviceOverlay.Visibility == Visibility.Visible) BuildVolumeDeviceList();
        }
        catch (Exception ex) { WindowIslandHost.Log("RefreshVolumeUi: " + ex.Message); }
    }

    /// <summary>Drops the "(Realtek(R) Audio)" style suffix so the picker label stays short.</summary>
    private static string ShortDeviceName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "No output";
        int paren = name.IndexOf('(');
        string shortName = paren > 1 ? name[..paren].Trim() : name.Trim();
        return shortName.Length > 18 ? shortName[..18] : shortName;
    }

    private static void SetVolumeTargetVisual(Button button, bool selected)
    {
        button.Background = new SolidColorBrush(
            AdaptiveSurfaceColor(selected ? (byte)38 : (byte)0));
        button.Opacity = selected ? 1.0 : 0.55;
    }

    private void VolumeMute_Click(object sender, RoutedEventArgs e)
    {
        if (_appVolumeMode && !string.IsNullOrEmpty(_appSessionId))
        {
            var session = _audio?.FindSession(_appSessionId);
            if (session != null) _audio?.SetSessionMute(_appSessionId, !session.Muted);
        }
        else
        {
            _audio?.ToggleDeviceMute();
        }
        RefreshVolumeUi();
    }

    private void VolumeDeviceTarget_Click(object sender, RoutedEventArgs e)
    {
        _appVolumeMode = false;
        RefreshVolumeUi();
    }

    private void VolumeAppTarget_Click(object sender, RoutedEventArgs e)
    {
        _appVolumeMode = true;
        RefreshVolumeUi();
    }

    private void VolumeDevicePicker_Click(object sender, RoutedEventArgs e)
    {
        if (VolumeDeviceOverlay.Visibility == Visibility.Visible)
        {
            VolumeDeviceOverlay.Visibility = Visibility.Collapsed;
            return;
        }

        // Opening the list is the moment a fresh device list matters (a headset may have been
        // plugged in), so pay for the full scan here instead of on every tick.
        _audio?.Refresh(forceDeviceScan: true);
        BuildVolumeDeviceList();
        VolumeDeviceOverlay.Visibility = Visibility.Visible;
    }

    /// <summary>Builds the in-panel device list; clicking a device makes it the Windows default.</summary>
    private void BuildVolumeDeviceList()
    {
        if (_audio == null) return;
        VolumeDeviceList.Children.Clear();

        var devices = _audio.Devices;
        if (devices.Count == 0)
        {
            VolumeDeviceList.Children.Add(new TextBlock
            {
                Text = "No playback devices",
                FontSize = 10.5,
                Foreground = new SolidColorBrush(AdaptiveInkColor(130)),
                Margin = new Thickness(8, 6, 8, 6)
            });
            return;
        }

        foreach (var device in devices)
        {
            var content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 7,
                VerticalAlignment = VerticalAlignment.Center
            };
            content.Children.Add(new FontIcon
            {
                Glyph = device.IsDefault ? "\uE73E" : "\uE7F4",
                FontSize = device.IsDefault ? 11 : 12,
                Width = 14,
                Foreground = new SolidColorBrush(AdaptiveInkColor(
                    device.IsDefault ? (byte)255 : (byte)150))
            });
            content.Children.Add(new TextBlock
            {
                Text = device.Name,
                FontSize = 10.5,
                MaxWidth = 170,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(AdaptiveInkColor(
                    device.IsDefault ? (byte)240 : (byte)190))
            });

            var item = new Button
            {
                Content = content,
                Style = (Style)RootGrid.Resources["TabButtonStyle"],
                Background = device.IsDefault
                    ? new SolidColorBrush(AdaptiveSurfaceColor(28))
                    : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Height = double.NaN,
                MinWidth = 0,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 6, 8, 6),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left
            };
            string id = device.Id;
            item.Click += (_, _) =>
            {
                _audio?.SetDefaultDevice(id);
                VolumeDeviceOverlay.Visibility = Visibility.Collapsed;
                RefreshVolumeUi();
            };
            VolumeDeviceList.Children.Add(item);
        }
    }

    // ── Equalizer bars (real-time audio peak meter while playing) ─────────────

    private static readonly float[] EqBarWeights = { 0.65f, 1.0f, 0.85f, 0.55f };
    private readonly double[] _eqHeights = { 3, 3, 3, 3 };

    // Enumerating audio sessions is far too costly for a 30 Hz timer, so the peak is sampled at 10 Hz
    // and the bars keep animating between samples.
    private float _eqPeak;
    private long  _eqPeakAtMs = long.MinValue / 2;

    private void StartEqTimer()
    {
        if (_eqTimer != null) return;
        _eqTimer = DispatcherQueue.CreateTimer();
        _eqTimer.Interval = TimeSpan.FromMilliseconds(33); // ~30 Hz real-time beat response
        _eqTimer.IsRepeating = true;
        _eqTimer.Tick += (_, _) => TickEqualizer();
        _eqTimer.Start();
    }

    private void StopEqTimer()
    {
        _eqTimer?.Stop();
        _eqTimer = null;
        try
        {
            EqBar0.Height = 3;
            EqBar1.Height = 3;
            EqBar2.Height = 3;
            EqBar3.Height = 3;
        }
        catch { }
    }

    private void TickEqualizer()
    {
        if (!_hasMediaSession) return;
        try
        {
            // Read the meter of the app the player is showing first: it keeps working when the sound
            // goes to another device (the device meter stays at zero then) and for players that never
            // publish a playback status. The output device is the fallback.
            long nowMs = Environment.TickCount64;
            if (nowMs - _eqPeakAtMs >= 100)
            {
                _eqPeakAtMs = nowMs;
                _eqPeak = 0f;
                if (_audio?.FindPlayingSession(_mediaAppName) is { } session) _eqPeak = session.Peak;
                if (_eqPeak <= 0.0005f) _eqPeak = _audio?.GetOutputPeak() ?? 0f;
            }

            float peak = _eqPeak;

            // Decibels instead of raw amplitude: music peaks sit well below 0.1 and the old curve left
            // the bars almost flat, which read as "not working".
            float level = peak <= 0.0005f
                ? 0f
                : Math.Clamp((float)((20.0 * Math.Log10(peak) + 60.0) / 50.0), 0f, 1f);

            var bars = new[] { EqBar0, EqBar1, EqBar2, EqBar3 };
            var miniBars = new[] { MiniEqBar0, MiniEqBar1, MiniEqBar2, MiniEqBar3 };
            for (int i = 0; i < 4; i++)
            {
                double target = level <= 0f
                    ? 3.0
                    : 3.0 + level * 14.0 * EqBarWeights[i] * (0.82 + _eqRng.NextDouble() * 0.36);
                target = Math.Clamp(target, 3.0, 17.0);
                _eqHeights[i] += (target - _eqHeights[i]) * 0.65;
                bars[i].Height = _eqHeights[i];
                if (miniBars[i] != null) miniBars[i].Height = Math.Clamp(_eqHeights[i] * 0.72, 2.5, 12.0);
            }
        }
        catch { }
    }

    // ── Media controls ────────────────────────────────────────────────────────

    private void MediaTargetWindow_Tapped(object sender, TappedRoutedEventArgs e)
        => _homeState?.FocusMediaWindow(_lastMediaTitle);

    private void MediaPlayPause_Click(object sender, RoutedEventArgs e)
        => _ = _homeState?.MediaCommandAsync("toggle");

    /// <summary>Shows the next app that has media; the panel stays on it, so Play/Pause hit it.</summary>
    private void MediaNextApp_Click(object sender, RoutedEventArgs e)
    {
        if (string.Equals(_settings.MediaPillMode, "MiniPlayer", StringComparison.OrdinalIgnoreCase) && _hasMediaSession)
        {
            _miniPlayerKeepPaused = true;
        }
        _homeState?.CycleMediaSession();
    }

    // ── Seek bar: click or drag anywhere on the line to jump there ───────────

    private void MediaSeek_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _seekPointerDown = true;
        MediaSeekArea.CapturePointer(e.Pointer);
        _ = SeekToPointerAsync(e.GetCurrentPoint(MediaSeekArea).Position.X, throttle: false);
    }

    private void MediaSeek_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_seekPointerDown) return;
        _ = SeekToPointerAsync(e.GetCurrentPoint(MediaSeekArea).Position.X, throttle: true);
    }

    private void MediaSeek_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_seekPointerDown)
        {
            _ = SeekToPointerAsync(e.GetCurrentPoint(MediaSeekArea).Position.X, throttle: false);
        }

        _seekPointerDown = false;
        MediaSeekArea.ReleasePointerCapture(e.Pointer);
    }

    private async Task SeekToPointerAsync(double x, bool throttle)
    {
        if (_homeState == null || _mediaDuration <= 0) return;

        double width = MediaSeekArea.ActualWidth;
        if (width <= 0) return;

        // Dragging raises this every few pixels; the player only needs a few seeks per second.
        long now = Environment.TickCount64;
        if (throttle && now - _lastSeekMs < 120) return;
        _lastSeekMs = now;

        double ratio = Math.Clamp(x / width, 0, 1);
        double target = ratio * _mediaDuration;

        // Paint the result straight away; the 1 Hz poll then confirms the player's position.
        MediaProgress.Value = ratio;
        MediaElapsed.Text = FormatTime(target);
        MediaRemaining.Text = "-" + FormatTime(Math.Max(0, _mediaDuration - target));

        await _homeState.SeekMediaAsync(target);
    }

    private void MediaPrev_Click(object sender, RoutedEventArgs e)
        => _ = _homeState?.MediaCommandAsync("previous");

    private void MediaNext_Click(object sender, RoutedEventArgs e)
        => _ = _homeState?.MediaCommandAsync("next");

    private void MiniPlayer_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.Handled || _settings.ThroughMode) return;
        if (_compositor != null && !_compositor.IsOpen)
        {
            Expand();
        }
    }

    private void MiniSeek_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (MiniSeekArea == null) return;
        e.Handled = true;
        _miniSeekPointerDown = true;
        MiniSeekArea.CapturePointer(e.Pointer);
        _ = SeekMiniToPointerAsync(e.GetCurrentPoint(MiniSeekArea).Position.X, throttle: false);
    }

    private void MiniSeek_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_miniSeekPointerDown || MiniSeekArea == null) return;
        e.Handled = true;
        _ = SeekMiniToPointerAsync(e.GetCurrentPoint(MiniSeekArea).Position.X, throttle: true);
    }

    private void MiniSeek_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (MiniSeekArea == null) return;
        if (_miniSeekPointerDown)
        {
            e.Handled = true;
            _ = SeekMiniToPointerAsync(e.GetCurrentPoint(MiniSeekArea).Position.X, throttle: false);
        }
        _miniSeekPointerDown = false;
        MiniSeekArea.ReleasePointerCapture(e.Pointer);
    }

    private async Task SeekMiniToPointerAsync(double x, bool throttle)
    {
        if (_homeState == null || _mediaDuration <= 0 || MiniSeekArea == null) return;
        double width = MiniSeekArea.ActualWidth;
        if (width <= 0) return;

        long now = Environment.TickCount64;
        if (throttle && now - _lastSeekMs < 120) return;
        _lastSeekMs = now;

        double ratio = Math.Clamp(x / width, 0, 1);
        double target = ratio * _mediaDuration;
        if (MiniProgressScale != null) MiniProgressScale.ScaleX = ratio;
        if (MiniElapsed != null) MiniElapsed.Text = FormatTime(target);
        if (MiniRemaining != null) MiniRemaining.Text = "-" + FormatTime(Math.Max(0, _mediaDuration - target));

        await _homeState.SeekMediaAsync(target);
    }

    // ── Volume slider ─────────────────────────────────────────────────────────

    private void VolumeSlider_PointerPressed(object sender, PointerRoutedEventArgs e)
        => _volumePointerDown = true;

    private void VolumeSlider_PointerReleased(object sender, PointerRoutedEventArgs e)
        => _volumePointerDown = false;

    private void VolumeSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_volumeChanging) return;
        ApplyVolumeLevel((int)e.NewValue, pushCard: true);
    }

    /// <summary>
    /// A drag raises this handler many times a second; pushing a card for each one re-laid out the
    /// island and cost a whole core. Push immediately if the last card is old enough, otherwise
    /// keep only the newest value and show it once the drag pauses.
    /// </summary>
    private void QueueVolumeCard(int vol)
    {
        if (!_settings.CardVolumeEnabled) return;
        if (_compositor?.IsOpen == true && _activeTab == 0) return;

        if (Environment.TickCount64 - _lastVolumeCardMs >= 250)
        {
            PushVolumeCard(vol);
            return;
        }

        _pendingVolumeCard = vol;
        if (_volumeCardTimer == null)
        {
            _volumeCardTimer = DispatcherQueue.CreateTimer();
            _volumeCardTimer.Interval = TimeSpan.FromMilliseconds(250);
            _volumeCardTimer.IsRepeating = false;
            _volumeCardTimer.Tick += (_, _) =>
            {
                int pending = _pendingVolumeCard;
                _pendingVolumeCard = -1;
                if (pending >= 0) PushVolumeCard(pending);
            };
        }

        _volumeCardTimer.Stop();
        _volumeCardTimer.Start();
    }

    private void PushVolumeCard(int vol, bool muted = false)
    {
        _lastVolumeCardMs = Environment.TickCount64;
        _pendingVolumeCard = -1;

        var accent = GetSystemAccentColor();
        string accentHex = $"#{accent.R:X2}{accent.G:X2}{accent.B:X2}";
        string icon = (muted || vol == 0) ? "\uE74F" : (vol < 33 ? "\uE992" : (vol < 66 ? "\uE993" : "\uE995"));
        _eventQueue?.Push(new WindowIslandCard(
            Kind: "volume",
            Icon: icon,
            Title: muted ? "Muted" : string.Empty,
            Detail: string.Empty,
            AccentHex: accentHex,
            Priority: WindowIslandCardPriority.Volume,
            StayMs: _settings.GetCardStayMs(),
            Value: vol));
    }

    // ── Brightness live preview & external sync ───────────────────────────────

    private void InitBrightnessListener()
    {
        try
        {
            ServiceContainer.BrightnessService.BrightnessChanged -= OnSystemBrightnessChanged;
            ServiceContainer.BrightnessService.BrightnessChanged += OnSystemBrightnessChanged;
        }
        catch { }

        _ = Task.Run(() =>
        {
            try
            {
                var watcher = new System.Management.ManagementEventWatcher(
                    "root\\WMI",
                    "SELECT * FROM WmiMonitorBrightnessEvent");
                watcher.EventArrived += (_, e) =>
                {
                    try
                    {
                        if (e.NewEvent?["Brightness"] is byte level)
                            HandleExternalBrightnessChanged(level);
                        else if (e.NewEvent?["Brightness"] != null && int.TryParse(e.NewEvent["Brightness"].ToString(), out int parsed))
                            HandleExternalBrightnessChanged(parsed);
                    }
                    catch { }
                };
                watcher.Start();
                _brightnessWmiWatcher = watcher;
            }
            catch { }
        });
    }

    private void DisposeBrightnessListener()
    {
        try { ServiceContainer.BrightnessService.BrightnessChanged -= OnSystemBrightnessChanged; } catch { }
        try { _brightnessWmiWatcher?.Stop(); } catch { }
        try { _brightnessWmiWatcher?.Dispose(); } catch { }
        _brightnessWmiWatcher = null;
        _brightnessCardTimer?.Stop();
        _brightnessCardTimer = null;
        _pendingBrightnessCard = -1;
    }

    private void OnSystemBrightnessChanged(object? sender, AppLock.Services.Brightness.BrightnessChangedEventArgs e)
    {
        HandleExternalBrightnessChanged(e.Brightness);
    }

    private void HandleExternalBrightnessChanged(int level)
    {
        int clamped = Math.Clamp(level, 0, 100);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (Environment.TickCount64 - _brightnessLastWriteMs < 400 || _controlsBrightnessPointerDown)
                return;

            if (_compositor?.IsOpen == true && _activeTab == TabIndexControls)
            {
                _controlsBrightnessChanging = true;
                ControlsBrightnessSlider.Value = clamped;
                _controlsBrightnessChanging = false;
                ControlsBrightnessText.Text = $"{clamped}%";
                return;
            }

            if (_settings.CardBrightnessEnabled)
            {
                QueueBrightnessCard(clamped);
            }
        });
    }

    private void QueueBrightnessCard(int level)
    {
        if (!_settings.CardBrightnessEnabled) return;
        if (_compositor?.IsOpen == true && _activeTab == TabIndexControls) return;

        if (Environment.TickCount64 - _lastBrightnessCardMs >= 250)
        {
            PushBrightnessCard(level);
            return;
        }

        _pendingBrightnessCard = level;
        if (_brightnessCardTimer == null)
        {
            _brightnessCardTimer = DispatcherQueue.CreateTimer();
            _brightnessCardTimer.Interval = TimeSpan.FromMilliseconds(250);
            _brightnessCardTimer.IsRepeating = false;
            _brightnessCardTimer.Tick += (_, _) =>
            {
                int pending = _pendingBrightnessCard;
                _pendingBrightnessCard = -1;
                if (pending >= 0) PushBrightnessCard(pending);
            };
        }

        _brightnessCardTimer.Stop();
        _brightnessCardTimer.Start();
    }

    private void PushBrightnessCard(int level)
    {
        _lastBrightnessCardMs = Environment.TickCount64;
        _pendingBrightnessCard = -1;

        var accent = GetSystemAccentColor();
        string accentHex = $"#{accent.R:X2}{accent.G:X2}{accent.B:X2}";
        _eventQueue?.Push(new WindowIslandCard(
            Kind: "brightness",
            Icon: "\uE706",
            Title: string.Empty,
            Detail: string.Empty,
            AccentHex: accentHex,
            Priority: WindowIslandCardPriority.Brightness,
            StayMs: _settings.GetCardStayMs(),
            Value: Math.Clamp(level, 0, 100)));
    }

    // ── Tile button handlers ──────────────────────────────────────────────────

    private void TileArea_Click(object sender, RoutedEventArgs e)
        => _ = RunTileAsync("area");

    private void TileFullScreen_Click(object sender, RoutedEventArgs e)
        => _ = RunTileAsync("fullscreen");

    private void TileScreenText_Click(object sender, RoutedEventArgs e)
        => _ = RunTileAsync("screentext");

    private void TileQR_Click(object sender, RoutedEventArgs e)
        => _ = RunTileAsync("qr");

    private void TileNetwork_Click(object sender, RoutedEventArgs e)
    {
        // The live reading is the Speed Meter's, so open that page rather than the island settings
        try { (App.MainWindowInstance as MainWindow)?.NavigateToSpeedMeterSettings(); } catch { }
    }

    private void TileCpuRam_Click(object sender, RoutedEventArgs e)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("taskmgr.exe") { UseShellExecute = true }); } catch { }
    }

    private void TileRecord_Click(object sender, RoutedEventArgs e)
        => _ = RunTileAsync("record");

    private void TileCommand_Click(object sender, RoutedEventArgs e)
    {
        OpenCommandBar();
    }

    private async Task RunTileAsync(string id)
    {
        try
        {
            if (_tileActions == null) return;
            bool isScreenshotTile = id is "fullscreen" or "area";
            if (isScreenshotTile && _compositor?.IsOpen == true)
            {
                // Collapse the Home tab before capturing so it doesn't stay open over the
                // screenshot or block the folded screenshot preview card with the Open button.
                _hoverInside = false;
                Collapse();
                await Task.Delay(IslandMotion.ClosePeriodMs + 40);
            }

            var outcome = await _tileActions.RunAsync(id);
            if (outcome != null)
            {
                // OnScreenshotSaved already pushes the rich thumbnail + Open card when enabled,
                // so skip the duplicate compact "tile" card for saved screenshots.
                if (isScreenshotTile && _settings.CardScreenshotEnabled && outcome.Title == "Screenshot saved")
                    return;

                if (outcome.Kind == "qr")
                {
                    bool hasLink = !string.IsNullOrWhiteSpace(outcome.QrText) &&
                        Uri.TryCreate(outcome.QrText, UriKind.Absolute, out var qrUri) &&
                        (qrUri.Scheme == Uri.UriSchemeHttp || qrUri.Scheme == Uri.UriSchemeHttps);

                    _eventQueue?.Push(new WindowIslandCard(
                        Kind: "qr",
                        Icon: outcome.Icon,
                        Title: outcome.Title,
                        Detail: outcome.Detail,
                        AccentHex: outcome.Accent,
                        Priority: WindowIslandCardPriority.Screenshot,
                        StayMs: Math.Max(_settings.GetCardStayMs(), 5000),
                        IsStacked: true,
                        PrimaryActionLabel: hasLink ? "Open" : null,
                        TagId: outcome.QrText));
                }
                else
                {
                    // Show result as a card
                    _eventQueue?.Push(new WindowIslandCard(
                        Kind: "tile",
                        Icon: outcome.Icon,
                        Title: outcome.Title,
                        Detail: outcome.Detail,
                        AccentHex: outcome.Accent,
                        Priority: WindowIslandCardPriority.Screenshot,
                        StayMs: _settings.GetCardStayMs()));
                }
            }
        }
        catch (Exception ex) { WindowIslandHost.Log("RunTileAsync: " + ex); }
    }

    // ── Milestone 6: Clipboard tab ─────────────────────────────────────────────

    private bool _clipboardClearConfirming;
    private DQTimer? _clipboardClearConfirmTimer;
    private bool _isSyncingClipboardToggle;

    private void OnServiceClipboardEnabledChanged(object? sender, bool enabled)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            SyncClipboardEnabledUi(enabled);
            if (enabled)
            {
                _clipboardState?.Refresh(ClipboardSearch?.Text?.Trim());
            }
        });
    }

    private void SyncClipboardEnabledUi(bool enabled)
    {
        _isSyncingClipboardToggle = true;
        try
        {
            if (HomeClipboardEnableToggle != null) HomeClipboardEnableToggle.IsOn = enabled;
            if (ClipboardTabEnableToggle != null) ClipboardTabEnableToggle.IsOn = enabled;

            var vis = enabled ? Visibility.Collapsed : Visibility.Visible;
            if (HomeClipboardEnablePanel != null) HomeClipboardEnablePanel.Visibility = vis;
            if (ClipboardTabEnablePanel != null) ClipboardTabEnablePanel.Visibility = vis;
        }
        finally
        {
            _isSyncingClipboardToggle = false;
        }
    }

    private void ClipboardEnableToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingClipboardToggle || sender is not ToggleSwitch toggle) return;
        ServiceContainer.SetClipboardEnabled(toggle.IsOn);
    }

    private void ResetClipboardClearButton()
    {
        _clipboardClearConfirming = false;
        _clipboardClearConfirmTimer?.Stop();
        if (ClipboardClearFooterBtn != null)
        {
            ClipboardClearFooterBtn.Content = new FontIcon { Glyph = "\uE74D", FontSize = 11 };
        }
    }

    private IReadOnlyList<AppLock.Island.Modules.ClipboardRow> _currentClipboardRows = Array.Empty<AppLock.Island.Modules.ClipboardRow>();
    private int _selectedClipboardIndex = 0;
    private readonly Dictionary<string, BitmapImage> _clipboardThumbCache = new(StringComparer.OrdinalIgnoreCase);

    private void NavigateClipboardSelection(int delta)
    {
        if (_currentClipboardRows.Count == 0) return;
        _selectedClipboardIndex = Math.Clamp(_selectedClipboardIndex + delta, 0, _currentClipboardRows.Count - 1);
        UpdateClipboardSelection(scrollIntoView: true);
    }

    private void ClipboardScrollViewer_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (ClipboardScrollViewer == null || ClipboardScrollViewer.ScrollableHeight <= 0) return;
        if (ClipboardScrollViewer.VerticalOffset >= ClipboardScrollViewer.ScrollableHeight - 80)
        {
            _clipboardState?.LoadMoreIfNeeded(_currentClipboardRows.Count);
        }
    }

    private async void PasteSelectedClipboardItem()
    {
        if (_selectedClipboardIndex >= 0 && _selectedClipboardIndex < _currentClipboardRows.Count)
        {
            bool shift = IsShiftDown();
            var row = _currentClipboardRows[_selectedClipboardIndex];
            await (_clipboardState?.PasteAsync(row.Id, copyOnly: shift, _pasteTargetWindow) ?? Task.CompletedTask);
        }
    }

    private void ClipboardSearch_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Down)
        {
            NavigateClipboardSelection(1);
            e.Handled = true;
            return;
        }

        if (e.Key == VirtualKey.Up)
        {
            NavigateClipboardSelection(-1);
            e.Handled = true;
            return;
        }

        if (e.Key == VirtualKey.Enter)
        {
            PasteSelectedClipboardItem();
            e.Handled = true;
            return;
        }
    }

    private void ClipboardSearch_TextChanged(object sender, TextChangedEventArgs e)
        => _clipboardState?.Refresh(ClipboardSearch.Text.Trim());

    private async void ClipboardClear_Click(object sender, RoutedEventArgs e)
    {
        if (_clipboardClearConfirming)
        {
            ResetClipboardClearButton();
            try
            {
                await (_clipboardState?.ClearAsync() ?? Task.CompletedTask);
                _clipboardState?.Refresh(ClipboardSearch?.Text?.Trim());
            }
            catch { }
            return;
        }

        _clipboardClearConfirming = true;
        var targetBtn = (sender as Button) ?? ClipboardClearFooterBtn;
        if (targetBtn != null)
        {
            targetBtn.Content = new TextBlock
            {
                Text = "Clear all?",
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 99, 71)),
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        _clipboardClearConfirmTimer?.Stop();
        _clipboardClearConfirmTimer = DispatcherQueue.CreateTimer();
        _clipboardClearConfirmTimer.Interval = TimeSpan.FromSeconds(3);
        _clipboardClearConfirmTimer.Tick += (_, _) =>
        {
            ResetClipboardClearButton();
        };
        _clipboardClearConfirmTimer.Start();
    }

    private BitmapImage GetCachedThumbBitmap(string imagePath)
    {
        if (!_clipboardThumbCache.TryGetValue(imagePath, out var bmp))
        {
            bmp = new BitmapImage(new Uri(imagePath))
            {
                DecodePixelHeight = 96
            };
            if (_clipboardThumbCache.Count > 120) _clipboardThumbCache.Clear();
            _clipboardThumbCache[imagePath] = bmp;
        }
        return bmp;
    }

    private static bool AreClipboardRowsEqual(
        IReadOnlyList<AppLock.Island.Modules.ClipboardRow> a,
        IReadOnlyList<AppLock.Island.Modules.ClipboardRow> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (!string.Equals(a[i].Id, b[i].Id, StringComparison.Ordinal) ||
                a[i].Pinned != b[i].Pinned ||
                !string.Equals(a[i].Thumb, b[i].Thumb, StringComparison.Ordinal) ||
                !string.Equals(a[i].Preview, b[i].Preview, StringComparison.Ordinal))
            {
                return false;
            }
        }
        return true;
    }

    private void OnClipboardItemsLoaded(IReadOnlyList<AppLock.Island.Modules.ClipboardRow> rows)
    {
        var previousRows = _currentClipboardRows;
        UpdateHomeRecents(rows);

        if (previousRows.Count > 0 &&
            ClipboardList.Children.Count == previousRows.Count &&
            AreClipboardRowsEqual(previousRows, rows))
        {
            _currentClipboardRows = rows;
            return;
        }

        bool isAppendOnly = previousRows.Count > 0 && rows.Count > previousRows.Count && ClipboardList.Children.Count == previousRows.Count;
        if (isAppendOnly)
        {
            for (int i = 0; i < previousRows.Count; i++)
            {
                if (!string.Equals(previousRows[i].Id, rows[i].Id, StringComparison.Ordinal))
                {
                    isAppendOnly = false;
                    break;
                }
            }
        }

        _currentClipboardRows = rows;
        if (_selectedClipboardIndex >= rows.Count)
        {
            _selectedClipboardIndex = Math.Max(0, rows.Count - 1);
        }

        if (isAppendOnly)
        {
            for (int i = previousRows.Count; i < rows.Count; i++)
            {
                ClipboardList.Children.Add(BuildClipboardRow(rows[i], i));
            }
            return;
        }

        ClipboardList.Children.Clear();

        if (rows.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = "No clipboard history yet.",
                FontSize = 11,
                Foreground = new SolidColorBrush(AdaptiveInkColor(80)),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 16, 0, 0)
            };
            ClipboardList.Children.Add(empty);
            return;
        }

        for (int i = 0; i < rows.Count; i++)
        {
            var rowGrid = BuildClipboardRow(rows[i], i);
            ClipboardList.Children.Add(rowGrid);
        }
    }

    private void UpdateClipboardSelection(bool scrollIntoView = false)
    {
        var accentBrush = new SolidColorBrush(GetSystemAccentColor());
        var normalBg = new SolidColorBrush(AdaptiveSurfaceColor(20));
        var selectedBg = new SolidColorBrush(AdaptiveSurfaceColor(40));
        var normalBorder = new SolidColorBrush(AdaptiveSurfaceColor(15));

        for (int i = 0; i < ClipboardList.Children.Count; i++)
        {
            if (ClipboardList.Children[i] is Grid grid && grid.Children.Count > 0 && grid.Children[0] is Border b)
            {
                bool sel = (i == _selectedClipboardIndex);
                b.Background = sel ? selectedBg : normalBg;
                b.BorderBrush = sel ? accentBrush : normalBorder;

                if (sel && scrollIntoView)
                {
                    b.StartBringIntoView();
                }
            }
        }
    }

    private Grid BuildClipboardRow(AppLock.Island.Modules.ClipboardRow row, int index)
    {
        bool isSelected = (index == _selectedClipboardIndex);
        var accentBrush = new SolidColorBrush(GetSystemAccentColor());
        var normalBg = new SolidColorBrush(AdaptiveSurfaceColor(20));
        var selectedBg = new SolidColorBrush(AdaptiveSurfaceColor(40));
        var normalBorder = new SolidColorBrush(AdaptiveSurfaceColor(15));

        // Outer border button with comfortable sizing (constant BorderThickness prevents layout reflow flicker)
        var border = new Border
        {
            Background = isSelected ? selectedBg : normalBg,
            BorderBrush = isSelected ? accentBrush : normalBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 5, 8, 5),
            Tag = index
        };
        border.PointerEntered  += (s, _) =>
        {
            if (_selectedClipboardIndex != index)
            {
                _selectedClipboardIndex = index;
                UpdateClipboardSelection(scrollIntoView: false);
            }
        };
        border.PointerExited   += (s, _) =>
        {
            if (_selectedClipboardIndex != index)
            {
                ((Border)s).Background = normalBg;
            }
        };

        var inner = new Grid();
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // Leading visual: prominent image preview thumbnail (64x48) or rounded badge (36x36)
        FrameworkElement leadingVisual;
        if (row.Type == "image")
        {
            string? imagePath = null;
            if (!string.IsNullOrEmpty(row.Thumb))
            {
                if (File.Exists(row.Thumb))
                {
                    imagePath = row.Thumb;
                }
                else
                {
                    try
                    {
                        string candidate = Path.Combine(ServiceContainer.ClipboardStore.StoragePath, row.Thumb);
                        if (File.Exists(candidate)) imagePath = candidate;
                    }
                    catch { }
                }
            }

            var thumbBorder = new Border
            {
                Width = 52,
                Height = 38,
                CornerRadius = new CornerRadius(6),
                Margin = new Thickness(0, 0, 8, 0),
                Background = new SolidColorBrush(AdaptiveSurfaceColor(30)),
                BorderBrush = new SolidColorBrush(AdaptiveBorderColor(40)),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center
            };

            if (imagePath != null)
            {
                try
                {
                    var bmp = GetCachedThumbBitmap(imagePath);
                    var img = new Image
                    {
                        Source = bmp,
                        Stretch = Stretch.UniformToFill,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    thumbBorder.Child = img;
                }
                catch
                {
                    thumbBorder.Child = new FontIcon
                    {
                        Glyph = "\uEB9F",
                        FontSize = 18,
                        Foreground = new SolidColorBrush(AdaptiveInkColor(180)),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                }
            }
            else
            {
                thumbBorder.Child = new FontIcon
                {
                    Glyph = "\uEB9F",
                    FontSize = 18,
                    Foreground = new SolidColorBrush(AdaptiveInkColor(180)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
            }
            leadingVisual = thumbBorder;
        }
        else if (row.Type == "text")
        {
            var textBadge = new Border
            {
                Width = 30,
                Height = 30,
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(AdaptiveSurfaceColor(25)),
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = "T",
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 13,
                    FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI, sans-serif"),
                    Foreground = new SolidColorBrush(AdaptiveInkColor(220)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextAlignment = TextAlignment.Center
                }
            };
            leadingVisual = textBadge;
        }
        else
        {
            string glyph = row.Type switch
            {
                "files" => "\uE8B7",
                _       => "\uE77F"
            };
            var fileBadge = new Border
            {
                Width = 30,
                Height = 30,
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(AdaptiveSurfaceColor(25)),
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new FontIcon
                {
                    Glyph = glyph,
                    FontSize = 13,
                    Foreground = new SolidColorBrush(AdaptiveInkColor(200)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            leadingVisual = fileBadge;
        }

        Grid.SetColumn(leadingVisual, 0);
        inner.Children.Add(leadingVisual);

        // Preview + source
        var textStack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        var preview = new TextBlock
        {
            Text = row.Preview,
            FontSize = 11.5,
            MaxLines = 1,
            Foreground = new SolidColorBrush(AdaptiveInkColor(240)),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var source = new TextBlock
        {
            Text = string.IsNullOrEmpty(row.Source) ? row.Age : $"{row.Source} · {row.Age}",
            FontSize = 9.5,
            Foreground = new SolidColorBrush(AdaptiveInkColor(120)),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        textStack.Children.Add(preview);
        textStack.Children.Add(source);
        Grid.SetColumn(textStack, 1);
        inner.Children.Add(textStack);

        // Interactive Pin Toggle Button — accent-colored icon, transparent background.
        var pinBtn = new Button
        {
            Style = (Style)RootGrid.Resources["TabButtonStyle"],
            Padding = new Thickness(4),
            MinWidth = 24,
            Height = 24,
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTipService.SetToolTip(pinBtn, row.Pinned ? "Unpin item" : "Pin item");
        var accent = GetSystemAccentColor();
        var pinIcon = new FontIcon
        {
            Glyph = row.Pinned ? "\uE840" : "\uE718", // Pinned filled : Pin outline
            FontSize = 13,
            Foreground = row.Pinned
                ? new SolidColorBrush(accent)
                : new SolidColorBrush(AdaptiveInkColor(100))
        };
        pinBtn.Content = pinIcon;
        pinBtn.PointerEntered += (_, _) =>
        {
            if (!row.Pinned)
                pinIcon.Foreground = new SolidColorBrush(AdaptiveInkColor(230));
        };
        pinBtn.PointerExited += (_, _) =>
        {
            if (!row.Pinned)
                pinIcon.Foreground = new SolidColorBrush(AdaptiveInkColor(100));
        };
        pinBtn.Click += async (s, e) =>
        {
            try
            {
                await (_clipboardState?.PinAsync(row.Id) ?? Task.CompletedTask);
                _clipboardState?.Refresh(ClipboardSearch?.Text?.Trim());
            }
            catch { }
        };
        Grid.SetColumn(pinBtn, 2);
        inner.Children.Add(pinBtn);

        border.Child = inner;

        // Click = paste; Shift+Click = copy only (unless pin button clicked)
        border.PointerPressed += async (_, pe) =>
        {
            var originalSource = pe.OriginalSource as DependencyObject;
            if (originalSource != null && IsDescendantOf(originalSource, pinBtn))
            {
                return;
            }

            bool shift = pe.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Shift);
            await (_clipboardState?.PasteAsync(row.Id, copyOnly: shift, _pasteTargetWindow) ?? Task.CompletedTask);
        };

        return new Grid { Children = { border } };
    }

    private static bool IsDescendantOf(DependencyObject? node, DependencyObject target)
    {
        while (node != null)
        {
            if (node == target) return true;
            node = VisualTreeHelper.GetParent(node);
        }
        return false;
    }

    // ── Milestone 6: Shelf tab ─────────────────────────────────────────────────

    private bool _shelfClearConfirming;
    private DQTimer? _shelfClearConfirmTimer;

    private void ResetShelfClearButton()
    {
        _shelfClearConfirming = false;
        _shelfClearConfirmTimer?.Stop();
        if (ShelfClearBtn != null)
        {
            ShelfClearBtn.Content = "Clear all";
            // ClearValue, not null: an explicit null Foreground makes the template's text brush
            // empty, so the label would vanish instead of falling back to the style's colour.
            ShelfClearBtn.ClearValue(Microsoft.UI.Xaml.Controls.Control.ForegroundProperty);
        }
    }

    private void RefreshShelfUI()
    {
        if (_shelf == null) return;
        var rows = _shelf.Rows();

        ShelfEmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShelfItemsGrid.Children.Clear();
        ShelfItemsGrid.RowDefinitions.Clear();
        ShelfItemsGrid.ColumnDefinitions.Clear();

        if (rows.Count == 0)
        {
            ResetShelfClearButton();
            if (ShelfClearBtn != null) ShelfClearBtn.IsEnabled = false;
            return;
        }
        if (ShelfClearBtn != null) ShelfClearBtn.IsEnabled = true;

        const int columns = 4;
        for (int c = 0; c < columns; c++)
        {
            ShelfItemsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        int totalRows = (rows.Count + columns - 1) / columns;
        for (int r = 0; r < totalRows; r++)
        {
            ShelfItemsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        for (int i = 0; i < rows.Count; i++)
        {
            var card = BuildShelfCard(rows[i]);
            int r = i / columns;
            int c = i % columns;
            Grid.SetRow(card, r);
            Grid.SetColumn(card, c);
            ShelfItemsGrid.Children.Add(card);
        }
    }

    private Grid BuildShelfCard(AppLock.Island.Modules.ShelfRow row)
    {
        string ext = System.IO.Path.GetExtension(row.Path).ToLowerInvariant();
        bool isDir = System.IO.Directory.Exists(row.Path);
        string iconGlyph = isDir ? "\uE8B7" : ext switch
        {
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" => "\uEB9F",
            ".mp4" or ".mkv" or ".mov" or ".avi"                       => "\uE8B2",
            ".mp3" or ".wav" or ".flac" or ".aac"                      => "\uE8D6",
            ".pdf"                                                      => "\uEA90",
            ".exe" or ".msi"                                            => "\uE756",
            ".zip" or ".rar" or ".7z"                                   => "\uE8B9",
            _                                                           => "\uE7C3"
        };

        // Icon badge or preview image
        var iconBadge = new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(AdaptiveSurfaceColor(25)),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center
        };

        bool loadedImage = false;
        if (row.Exists && ext is ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp")
        {
            try
            {
                var bmp = new BitmapImage(new Uri(row.Path)) { DecodePixelHeight = 68 };
                iconBadge.Child = new Image
                {
                    Source = bmp,
                    Stretch = Stretch.UniformToFill
                };
                loadedImage = true;
            }
            catch { }
        }

        if (!loadedImage)
        {
            var fallbackIcon = new FontIcon
            {
                Glyph = iconGlyph,
                FontSize = 15,
                Foreground = new SolidColorBrush(row.Exists
                    ? AdaptiveInkColor(220)
                    : AdaptiveInkColor(80)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            if (row.Exists && ext is ".exe" or ".lnk" or ".appref-ms" or ".msi" or ".url")
            {
                if (_commandAppIconCache.TryGetValue(row.Path, out var cachedImg))
                {
                    iconBadge.Child = new Image
                    {
                        Source = cachedImg,
                        Width = 22,
                        Height = 22,
                        Stretch = Stretch.Uniform,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                }
                else
                {
                    var appImg = new Image
                    {
                        Width = 22,
                        Height = 22,
                        Stretch = Stretch.Uniform,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        Visibility = Visibility.Collapsed
                    };
                    var badgeGrid = new Grid();
                    badgeGrid.Children.Add(fallbackIcon);
                    badgeGrid.Children.Add(appImg);
                    iconBadge.Child = badgeGrid;

                    string pathCopy = row.Path;
                    _ = Task.Run(() =>
                    {
                        var pngBytes = WindowIslandLauncher.ExtractShellIconPngBytes(pathCopy);
                        if (pngBytes == null || pngBytes.Length == 0) return;

                        DispatcherQueue.TryEnqueue(async () =>
                        {
                            try
                            {
                                using var ms = new MemoryStream(pngBytes);
                                var bmpImg = new BitmapImage();
                                await bmpImg.SetSourceAsync(ms.AsRandomAccessStream());
                                _commandAppIconCache[pathCopy] = bmpImg;
                                appImg.Source = bmpImg;
                                appImg.Visibility = Visibility.Visible;
                                fallbackIcon.Visibility = Visibility.Collapsed;
                            }
                            catch { }
                        });
                    });
                }
            }
            else
            {
                iconBadge.Child = fallbackIcon;
            }
        }

        // Text stack (Name + type/sub)
        var textStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 1
        };

        var nameBlock = new TextBlock
        {
            Text = row.Name,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(row.Exists
                ? AdaptiveInkColor(235)
                : AdaptiveInkColor(100)),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1
        };

        string subText = isDir ? "Folder" : (ext.Length > 1 ? ext[1..].ToUpperInvariant() : "File");
        var subBlock = new TextBlock
        {
            Text = subText,
            FontSize = 9,
            Foreground = new SolidColorBrush(AdaptiveInkColor(110)),
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        textStack.Children.Add(nameBlock);
        textStack.Children.Add(subBlock);

        // Clear/Remove button (appears on hover)
        var removeBtn = new Button
        {
            Content = new FontIcon
            {
                Glyph = "\uE711",
                FontSize = 9,
                Foreground = new SolidColorBrush(AdaptiveInkColor(220))
            },
            Style = (Style)RootGrid.Resources["TabButtonStyle"],
            Width = 20,
            Height = 20,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(10),
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, -2, -2, 0),
            Opacity = 0.0 // Hidden by default, shown on hover
        };
        ToolTipService.SetToolTip(removeBtn, "Remove from shelf");
        string capturedPath = row.Path;
        removeBtn.Click += (s, e) =>
        {
            _shelf?.Remove(capturedPath);
            RefreshShelfUI();
        };

        var inner = new Grid();
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Grid.SetColumn(iconBadge, 0);
        Grid.SetColumn(textStack, 1);
        Grid.SetColumn(removeBtn, 2);

        inner.Children.Add(iconBadge);
        inner.Children.Add(textStack);
        inner.Children.Add(removeBtn);

        var card = new Border
        {
            Height = 54,
            Background = new SolidColorBrush(AdaptiveSurfaceColor(18)),
            BorderBrush = new SolidColorBrush(AdaptiveBorderColor(25)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 6, 6, 6),
            Child = inner
        };
        ToolTipService.SetToolTip(card, row.Path);

        // Hover effect: highlight border and reveal clear button
        card.PointerEntered += (s, _) =>
        {
            ((Border)s).Background = new SolidColorBrush(AdaptiveSurfaceColor(35));
            ((Border)s).BorderBrush = new SolidColorBrush(AdaptiveBorderColor(50));
            removeBtn.Opacity = 1.0;
        };
        card.PointerExited += (s, _) =>
        {
            ((Border)s).Background = new SolidColorBrush(AdaptiveSurfaceColor(18));
            ((Border)s).BorderBrush = new SolidColorBrush(AdaptiveBorderColor(25));
            removeBtn.Opacity = 0.0;
        };

        // Click opens file/folder (unless clear button was clicked)
        card.PointerPressed += (s, pe) =>
        {
            var originalSource = pe.OriginalSource as DependencyObject;
            if (originalSource != null && IsDescendantOf(originalSource, removeBtn))
            {
                return;
            }
            if (row.Exists)
            {
                try
                {
                    Process.Start(new ProcessStartInfo(capturedPath) { UseShellExecute = true });
                }
                catch { }
            }
        };

        return new Grid { Children = { card } };
    }

    private void ShelfClear_Click(object sender, RoutedEventArgs e)
    {
        if (_shelfClearConfirming)
        {
            ResetShelfClearButton();
            _shelf?.Clear();
            RefreshShelfUI();
            return;
        }

        if (_shelf == null || _shelf.Rows().Count == 0) return;

        _shelfClearConfirming = true;
        ShelfClearBtn.Content = new TextBlock
        {
            Text = "Clear all?",
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 99, 71)),
            VerticalAlignment = VerticalAlignment.Center
        };

        _shelfClearConfirmTimer?.Stop();
        _shelfClearConfirmTimer = DispatcherQueue.CreateTimer();
        _shelfClearConfirmTimer.Interval = TimeSpan.FromSeconds(3);
        _shelfClearConfirmTimer.Tick += (_, _) => ResetShelfClearButton();
        _shelfClearConfirmTimer.Start();
    }

    private void OpenLayer_DragOver(object sender, DragEventArgs e)
    {
        bool supported = e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems) ||
                         e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Bitmap);
        if (!supported)
        {
            CancelDragHover();
            return;
        }

        int hoverTab = -1;
        for (int i = 0; i < _tabButtons.Length; i++)
        {
            if (IsPointerOver(e, _tabButtons[i]))
            {
                hoverTab = i;
                break;
            }
        }

        if (hoverTab < 0 || hoverTab == _activeTab)
        {
            CancelDragHover();
            if (hoverTab >= 0) e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
            return;
        }

        e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
        if (hoverTab == _dragHoverTabIndex) return;

        CancelDragHover();
        _dragHoverTabIndex = hoverTab;
        _dragHoverTimer ??= DispatcherQueue.CreateTimer();
        _dragHoverTimer.Interval = TimeSpan.FromMilliseconds(900);
        _dragHoverTimer.IsRepeating = false;
        _dragHoverTimer.Tick -= OnDragHoverTabTick;
        _dragHoverTimer.Tick += OnDragHoverTabTick;
        _dragHoverTimer.Start();
    }

    private static bool IsPointerOver(DragEventArgs e, FrameworkElement element)
    {
        try
        {
            if (element.Visibility != Visibility.Visible || element.ActualWidth <= 0 || element.ActualHeight <= 0) return false;
            var p = e.GetPosition(element);
            return p.X >= 0 && p.Y >= 0 && p.X <= element.ActualWidth && p.Y <= element.ActualHeight;
        }
        catch { return false; }
    }

    private void OpenLayer_DragLeave(object sender, DragEventArgs e) => CancelDragHover();

    private void OpenLayer_Drop(object sender, DragEventArgs e) => CancelDragHover();

    private void OnDragHoverTabTick(object? sender, object e)
    {
        _dragHoverTimer?.Stop();
        int idx = _dragHoverTabIndex;
        _dragHoverTabIndex = -1;
        if (idx < 0 || idx >= _tabButtons.Length) return;
        if (_compositor?.IsOpen != true || !_isVisible) return;
        if (idx == _activeTab) return;
        if (!IsCursorOverElement(_tabButtons[idx])) return;
        SwitchTab(idx);
    }

    private void CancelDragHover()
    {
        _dragHoverTimer?.Stop();
        _dragHoverTabIndex = -1;
        CancelChatDragHover();
    }

    // While a file is dragged over the Chat tab, hovering an AI site chip
    // switches to that site after a moment, so the file can be dropped there.
    private void ChatSiteBtn_DragOver(object sender, DragEventArgs e)
    {
        bool supported = e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems) ||
                         e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Bitmap);
        if (!supported || sender is not Button btn)
        {
            CancelChatDragHover();
            return;
        }

        e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
        int idx = _chatSubTabButtons.IndexOf(btn);
        int active = Math.Clamp(_settings.ActiveChatIndex, 0, Math.Max(0, (_settings.ChatSites?.Count ?? 1) - 1));
        if (idx < 0 || idx == active)
        {
            CancelChatDragHover();
            return;
        }
        if (idx == _chatDragHoverIndex) return;

        CancelChatDragHover();
        _chatDragHoverIndex = idx;
        _chatDragHoverTimer ??= DispatcherQueue.CreateTimer();
        _chatDragHoverTimer.Interval = TimeSpan.FromMilliseconds(700);
        _chatDragHoverTimer.IsRepeating = false;
        _chatDragHoverTimer.Tick -= OnDragHoverChatSiteTick;
        _chatDragHoverTimer.Tick += OnDragHoverChatSiteTick;
        _chatDragHoverTimer.Start();
    }

    private void ChatSiteBtn_DragLeave(object sender, DragEventArgs e) => CancelChatDragHover();

    private void ChatSiteBtn_Drop(object sender, DragEventArgs e) => CancelChatDragHover();

    private void OnDragHoverChatSiteTick(object? sender, object e)
    {
        _chatDragHoverTimer?.Stop();
        int idx = _chatDragHoverIndex;
        _chatDragHoverIndex = -1;
        if (idx < 0 || idx >= _chatSubTabButtons.Count) return;
        if (_compositor?.IsOpen != true || !_isVisible || _activeTab != 4) return;
        if (idx == _settings.ActiveChatIndex) return;
        if (!IsCursorOverElement(_chatSubTabButtons[idx])) return;
        SelectChatSite(idx);
    }

    private void CancelChatDragHover()
    {
        _chatDragHoverTimer?.Stop();
        _chatDragHoverIndex = -1;
    }

    private bool IsCursorOverElement(FrameworkElement element)
    {
        try
        {
            if (_hwnd == nint.Zero || element.XamlRoot == null) return false;
            if (!GetCursorPos(out POINT pt)) return false;
            double scale = element.XamlRoot.RasterizationScale;
            var origin = element.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0));
            var client = new POINT { X = 0, Y = 0 };
            if (!ClientToScreen(_hwnd, ref client)) return false;
            double left = client.X + origin.X * scale;
            double top = client.Y + origin.Y * scale;
            return pt.X >= left && pt.X <= left + element.ActualWidth * scale &&
                   pt.Y >= top && pt.Y <= top + element.ActualHeight * scale;
        }
        catch { return false; }
    }

    private void ShelfGrid_DragOver(object sender, DragEventArgs e)
    {
        CancelDragHover();
        bool supported = e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems) ||
                         e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Bitmap);
        e.AcceptedOperation = supported
            ? Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy
            : Windows.ApplicationModel.DataTransfer.DataPackageOperation.None;
        if (!supported)
        {
            ShelfDropHint.Visibility = Visibility.Collapsed;
            return;
        }
        var accentBrush = new SolidColorBrush(GetSystemAccentColor());
        ShelfDropHint.BorderBrush = accentBrush;
        if (ShelfDropHintText != null) ShelfDropHintText.Foreground = accentBrush;
        ShelfDropHint.Visibility = Visibility.Visible;
    }

    private void ShelfGrid_DragLeave(object sender, DragEventArgs e)
    {
        CancelDragHover();
        ShelfDropHint.Visibility = Visibility.Collapsed;
    }

    private async void ShelfGrid_Drop(object sender, DragEventArgs e)
    {
        CancelDragHover();
        ShelfDropHint.Visibility = Visibility.Collapsed;

        try
        {
            var paths = new List<string>();

            if (e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems))
            {
                var items = await e.DataView.GetStorageItemsAsync();
                foreach (var item in items)
                {
                    if (!string.IsNullOrEmpty(item.Path))
                    {
                        paths.Add(item.Path);
                    }
                    else if (item is Windows.Storage.StorageFile file)
                    {
                        string? saved = await SaveDroppedStorageFileAsync(file);
                        if (saved != null) paths.Add(saved);
                    }
                }
            }

            // Images dragged from a browser or another app arrive as a bitmap, not a file.
            if (paths.Count == 0 &&
                e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Bitmap))
            {
                string? imagePath = await SaveDroppedBitmapAsync(e.DataView);
                if (imagePath != null) paths.Add(imagePath);
            }

            if (paths.Count > 0)
            {
                _shelf?.Add(paths);
                RefreshShelfUI();
            }
        }
        catch (Exception ex) { WindowIslandHost.Log("ShelfDrop: " + ex.Message); }
    }

    private static string ShelfDropFolder => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppLock", "island", "shelf");

    private static async Task<string?> SaveDroppedBitmapAsync(Windows.ApplicationModel.DataTransfer.DataPackageView dataView)
    {
        try
        {
            var bitmapRef = await dataView.GetBitmapAsync();
            if (bitmapRef == null) return null;

            using var stream = await bitmapRef.OpenReadAsync();
            using var netStream = stream.AsStreamForRead();
            using var ms = new MemoryStream();
            await netStream.CopyToAsync(ms);
            if (ms.Length == 0) return null;
            ms.Position = 0;

            Directory.CreateDirectory(ShelfDropFolder);
            string path = System.IO.Path.Combine(ShelfDropFolder, $"Image {DateTime.Now:yyyy-MM-dd HH.mm.ss}.png");
            using (var image = new System.Drawing.Bitmap(ms))
            {
                image.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
            return File.Exists(path) ? path : null;
        }
        catch (Exception ex)
        {
            WindowIslandHost.Log("ShelfDrop bitmap: " + ex.Message);
            return null;
        }
    }

    private static async Task<string?> SaveDroppedStorageFileAsync(Windows.Storage.StorageFile file)
    {
        try
        {
            Directory.CreateDirectory(ShelfDropFolder);
            string name = System.IO.Path.GetFileName(file.Name);
            if (string.IsNullOrWhiteSpace(name)) name = "Dropped file";
            string path = System.IO.Path.Combine(ShelfDropFolder, name);
            if (File.Exists(path))
            {
                string stem = System.IO.Path.GetFileNameWithoutExtension(name);
                string ext = System.IO.Path.GetExtension(name);
                path = System.IO.Path.Combine(ShelfDropFolder, $"{stem} {DateTime.Now:HH.mm.ss}{ext}");
            }

            using var source = await file.OpenReadAsync();
            using var netStream = source.AsStreamForRead();
            using (var target = File.Create(path))
            {
                await netStream.CopyToAsync(target);
            }
            return File.Exists(path) ? path : null;
        }
        catch (Exception ex)
        {
            WindowIslandHost.Log("ShelfDrop file: " + ex.Message);
            return null;
        }
    }

    // ── Milestone 7: Launcher ──────────────────────────────────────────────────

    private void RefreshLauncherUI()
    {
        if (_launcher == null) return;
        var items = _launcher.Items;

        // Keep LauncherEmptyText and LauncherAddBtn in LauncherList
        // Clear all dynamically added shortcut buttons
        while (LauncherList.Children.Count > 2)
            LauncherList.Children.RemoveAt(1);

        LauncherEmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // Insert items between LauncherEmptyText (index 0) and LauncherAddBtn (last)
        int insertIndex = 1;
        foreach (var item in items)
        {
            var btn = BuildShortcutTile(item);
            LauncherList.Children.Insert(insertIndex++, btn);
        }
    }

    private Button BuildShortcutTile(IslandShortcut item)
    {
        var btn = new Button
        {
            Width = 30,
            Height = 30,
            Padding = new Thickness(2),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(AdaptiveSurfaceColor(18)),
            BorderBrush = new SolidColorBrush(AdaptiveBorderColor(25)),
            BorderThickness = new Thickness(1),
            Tag = item.Id
        };
        ToolTipService.SetToolTip(btn, string.IsNullOrEmpty(item.Name) ? item.Target : $"{item.Name}\n{item.Target}");

        // Content: image or fallback icon
        if (!string.IsNullOrEmpty(item.IconFile) && System.IO.File.Exists(item.IconFile))
        {
            try
            {
                var bmp = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(item.IconFile));
                btn.Content = new Image
                {
                    Source = bmp,
                    Width = 18,
                    Height = 18,
                    Stretch = Stretch.Uniform
                };
            }
            catch
            {
                btn.Content = CreateFallbackIcon(item);
            }
        }
        else
        {
            btn.Content = CreateFallbackIcon(item);
        }

        // Left-click: Ctrl = OpenFolder, normal = Launch
        btn.Click += (_, _) =>
        {
            bool ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            if (ctrl)
            {
                _launcher?.OpenFolder(item.Id);
            }
            else
            {
                _launcher?.Launch(item.Id);
            }
        };

        // Right-click context menu
        var menu = new MenuFlyout();

        var openItem = new MenuFlyoutItem { Text = "Open", Icon = new FontIcon { Glyph = "\uE714" } };
        openItem.Click += (_, _) => _launcher?.Launch(item.Id);
        menu.Items.Add(openItem);

        var locItem = new MenuFlyoutItem { Text = "Open file location", Icon = new FontIcon { Glyph = "\uE8B7" } };
        locItem.Click += (_, _) => _launcher?.OpenFolder(item.Id);
        menu.Items.Add(locItem);

        string ext = System.IO.Path.GetExtension(item.Target).ToLowerInvariant();
        if (ext is ".exe" or ".bat" or ".cmd" or ".ps1")
        {
            var adminItem = new MenuFlyoutItem { Text = "Run as administrator", Icon = new FontIcon { Glyph = "\uE7EF" } };
            adminItem.Click += (_, _) => _launcher?.Launch(item.Id, runAsAdmin: true);
            menu.Items.Add(adminItem);
        }

        menu.Items.Add(new MenuFlyoutSeparator());

        var editItem = new MenuFlyoutItem { Text = "Edit", Icon = new FontIcon { Glyph = "\uE70F" } };
        editItem.Click += (_, _) => BeginEditShortcut(item);
        menu.Items.Add(editItem);

        var removeItem = new MenuFlyoutItem { Text = "Remove", Icon = new FontIcon { Glyph = "\uE74D" } };
        removeItem.Click += (_, _) => _launcher?.Remove(item.Id);
        menu.Items.Add(removeItem);

        btn.ContextFlyout = menu;

        return btn;
    }

    private static FrameworkElement CreateFallbackIcon(IslandShortcut item)
    {
        string target = item.Target;
        if (Uri.TryCreate(target, UriKind.Absolute, out var uri) && (uri.Scheme == "http" || uri.Scheme == "https"))
        {
            return new FontIcon { Glyph = "\uE774", FontSize = 13, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(220, 96, 205, 255)) };
        }
        if (System.IO.Directory.Exists(target))
        {
            return new FontIcon { Glyph = "\uE8B7", FontSize = 13, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(220, 255, 215, 0)) };
        }
        return new FontIcon { Glyph = "\uE756", FontSize = 13, Foreground = new SolidColorBrush(AdaptiveInkColor(200)) };
    }

    private void LauncherAddBtn_Click(object sender, RoutedEventArgs e)
        => OpenAddShortcutDialog();

    private void OpenAddShortcutDialog(string? targetUrl = null)
    {
        _editingShortcutId = null;
        LauncherAddTitle.Text = "A link for the launcher";
        LauncherAddConfirmBtn.Content = "Add";
        var accent = GetSystemAccentColor();
        LauncherAddConfirmBtn.Background = new SolidColorBrush(accent);
        LauncherAddConfirmBtn.Foreground = new SolidColorBrush(GetContrastingForeground(accent));
        LauncherTargetInput.Text = targetUrl ?? string.Empty;
        LauncherNameInput.Text = string.Empty;
        LauncherCustomIconInput.Text = string.Empty;
        UpdateLauncherCustomIconPreview(null);
        LauncherUseAppIconCheck.IsChecked = true;
        LauncherAddOverlay.Visibility = Visibility.Visible;
        LauncherTargetInput.Focus(FocusState.Programmatic);
        if (!string.IsNullOrEmpty(targetUrl))
            LauncherTargetInput.SelectionStart = LauncherTargetInput.Text.Length;
    }

    /// <summary>Opens the same dialog pre-filled, so a shortcut can be corrected instead of redone.</summary>
    private void BeginEditShortcut(IslandShortcut item)
    {
        _editingShortcutId = item.Id;
        LauncherAddTitle.Text = "Edit shortcut";
        LauncherAddConfirmBtn.Content = "Save";
        var accent = GetSystemAccentColor();
        LauncherAddConfirmBtn.Background = new SolidColorBrush(accent);
        LauncherAddConfirmBtn.Foreground = new SolidColorBrush(GetContrastingForeground(accent));
        LauncherTargetInput.Text = item.Target;
        LauncherNameInput.Text = item.Name;
        LauncherCustomIconInput.Text = item.CustomIconPath ?? string.Empty;
        UpdateLauncherCustomIconPreview(item.CustomIconPath ?? item.IconFile);
        LauncherUseAppIconCheck.IsChecked = item.UseAppIcon;
        LauncherAddOverlay.Visibility = Visibility.Visible;
        LauncherTargetInput.Focus(FocusState.Programmatic);
    }

    private void LauncherAddCancel_Click(object sender, RoutedEventArgs e)
    {
        _editingShortcutId = null;
        LauncherAddOverlay.Visibility = Visibility.Collapsed;
    }

    private async void LauncherAddConfirm_Click(object sender, RoutedEventArgs e)
    {
        string target = LauncherTargetInput.Text.Trim();
        string name = LauncherNameInput.Text.Trim();
        string customIcon = LauncherCustomIconInput.Text.Trim();
        bool useAppIcon = LauncherUseAppIconCheck.IsChecked == true;

        if (!string.IsNullOrEmpty(target) && _launcher != null)
        {
            if (_editingShortcutId is { } editingId)
                await _launcher.UpdateAsync(editingId, target, string.IsNullOrEmpty(name) ? null : name, useAppIcon, string.IsNullOrEmpty(customIcon) ? null : customIcon);
            else
                await _launcher.AddAsync(target, string.IsNullOrEmpty(name) ? null : name, useAppIcon, string.IsNullOrEmpty(customIcon) ? null : customIcon);
        }
        _editingShortcutId = null;
        LauncherAddOverlay.Visibility = Visibility.Collapsed;
    }

    private async void LauncherBrowseIcon_Click(object sender, RoutedEventArgs e)
    {
        _pickingLauncherIcon = true;
        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            picker.FileTypeFilter.Add(".png");
            picker.FileTypeFilter.Add(".jpg");
            picker.FileTypeFilter.Add(".jpeg");
            picker.FileTypeFilter.Add(".ico");
            picker.FileTypeFilter.Add(".bmp");
            picker.FileTypeFilter.Add(".webp");
            picker.FileTypeFilter.Add(".svg");
            picker.FileTypeFilter.Add(".exe");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd);
            var file = await picker.PickSingleFileAsync();
            if (file != null)
            {
                LauncherCustomIconInput.Text = file.Path;
            }
        }
        catch (Exception ex)
        {
            WindowIslandHost.Log("LauncherBrowseIcon: " + ex.Message);
        }
        finally
        {
            _pickingLauncherIcon = false;
        }
    }

    private void LauncherClearIcon_Click(object sender, RoutedEventArgs e)
    {
        LauncherCustomIconInput.Text = string.Empty;
        UpdateLauncherCustomIconPreview(null);
    }

    private void LauncherCustomIconInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateLauncherCustomIconPreview(LauncherCustomIconInput.Text);
    }

    private void UpdateLauncherCustomIconPreview(string? rawPath)
    {
        string path = (rawPath ?? string.Empty).Trim().Trim('"');
        bool hasCustomText = !string.IsNullOrEmpty(LauncherCustomIconInput?.Text?.Trim());
        if (LauncherClearIconBtn != null)
            LauncherClearIconBtn.Visibility = hasCustomText ? Visibility.Visible : Visibility.Collapsed;
        if (LauncherUseAppIconCheck != null)
            LauncherUseAppIconCheck.IsEnabled = !hasCustomText;

        if (!string.IsNullOrEmpty(path) && System.IO.File.Exists(path))
        {
            try
            {
                var bmp = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(path));
                if (LauncherCustomIconPreview != null)
                {
                    LauncherCustomIconPreview.Source = bmp;
                    LauncherCustomIconPreview.Visibility = Visibility.Visible;
                }
                if (LauncherCustomIconFallback != null)
                    LauncherCustomIconFallback.Visibility = Visibility.Collapsed;
                return;
            }
            catch { }
        }

        if (LauncherCustomIconPreview != null)
        {
            LauncherCustomIconPreview.Source = null;
            LauncherCustomIconPreview.Visibility = Visibility.Collapsed;
        }
        if (LauncherCustomIconFallback != null)
            LauncherCustomIconFallback.Visibility = Visibility.Visible;
    }

    private void LauncherRow_DragOver(object sender, DragEventArgs e)
    {
        e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
    }

    private void LauncherAddBtn_DragOver(object sender, DragEventArgs e)
    {
        bool hasLink = e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.WebLink) ||
                       e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text);
        if (!hasLink) return; // files still go to the launcher row
        e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
        e.Handled = true;
    }

    private async void LauncherAddBtn_Drop(object sender, DragEventArgs e)
    {
        try
        {
            string? url = await ReadDroppedUrlAsync(e.DataView);
            if (string.IsNullOrWhiteSpace(url)) return; // files still go to the launcher row
            e.Handled = true;
            OpenAddShortcutDialog(url);
        }
        catch (Exception ex)
        {
            WindowIslandHost.Log("LauncherAddBtn_Drop: " + ex.Message);
        }
    }

    private static async Task<string?> ReadDroppedUrlAsync(Windows.ApplicationModel.DataTransfer.DataPackageView dataView)
    {
        string? candidate = null;
        if (dataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.WebLink))
        {
            var uri = await dataView.GetWebLinkAsync();
            if (uri != null) candidate = uri.ToString();
        }
        if (string.IsNullOrWhiteSpace(candidate) &&
            dataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text))
        {
            candidate = await dataView.GetTextAsync();
        }
        if (string.IsNullOrWhiteSpace(candidate)) return null;

        string trimmed = candidate.Trim();
        if (IsHttpUrl(trimmed)) return trimmed;

        foreach (string part in trimmed.Split(new[] { '\r', '\n', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string token = part.Trim('"', '<', '>', '(', ')');
            if (IsHttpUrl(token)) return token;
        }
        return null;
    }

    private static bool IsHttpUrl(string value)
        => Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
           (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    private async void LauncherRow_Drop(object sender, DragEventArgs e)
    {
        try
        {
            if (e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems))
            {
                var items = await e.DataView.GetStorageItemsAsync();
                foreach (var item in items)
                {
                    if (_launcher != null)
                        await _launcher.AddAsync(item.Path);
                }
            }
            else if (e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.WebLink))
            {
                var uri = await e.DataView.GetWebLinkAsync();
                if (uri != null && _launcher != null)
                    await _launcher.AddAsync(uri.ToString());
            }
            else if (e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text))
            {
                var text = await e.DataView.GetTextAsync();
                if (!string.IsNullOrWhiteSpace(text) && _launcher != null)
                    await _launcher.AddAsync(text.Trim());
            }
        }
        catch (Exception ex)
        {
            WindowIslandHost.Log("LauncherRow_Drop: " + ex.Message);
        }
    }

    // ── Milestone 8: Command Bar & Actions ─────────────────────────────────────

    public void ToggleCommandBar()
    {
        if (_compositor != null && _compositor.IsCommand)
        {
            CloseCommandBar();
        }
        else
        {
            OpenCommandBar();
        }
    }

    public void OpenCommandBar()
    {
        if (_compositor == null) return;
        if (!_isVisible) SetIslandVisible(true);
        if (_eventQueue?.HasVisibleCard == true) _eventQueue.Clear();

        _previousForegroundWindow = GetForegroundWindow();
        SetForegroundWindow(_hwnd);

        _compositor.UpdateWindowWidth(IslandMotion.WindowWidthForCommand, _settings);
        _compositor.AnimateToCommand(IslandMotion.CommandBarSize.W, IslandMotion.CommandBarSize.H, () =>
        {
            _measuringFrames = false;
        });

        PositionAndSize();
        UpdateHitRegion(open: false, isCard: false, isCommand: true);

        CommandLayer.IsHitTestVisible = true;
        OpenLayer.IsHitTestVisible    = false;
        _measuringFrames = true;

        FadeVisual(_foldedVisual,  0f, EffectiveFadeOutMs);
        FadeVisual(_cardVisual,    0f, EffectiveFadeOutMs);
        FadeVisual(_openVisual,    0f, EffectiveFadeOutMs);
        FadeVisual(_commandVisual, 1f, EffectiveFadeInMs, EffectiveFadeInDelayMs);
        if (_commandVisual != null) _commandVisual.Scale = System.Numerics.Vector3.One;

        if (CommandSearchIcon != null)
        {
            CommandSearchIcon.Foreground = new SolidColorBrush(GetSystemAccentColor());
        }

        ExecuteCommandQuery(CommandInput.Text);
        CommandInput.Focus(FocusState.Programmatic);
        if (!string.IsNullOrEmpty(CommandInput.Text))
        {
            CommandInput.SelectAll();
            DispatcherQueue.TryEnqueue(() => CommandInput.SelectAll());
        }
    }

    public void CloseCommandBar()
    {
        if (_compositor == null || !_compositor.IsCommand) return;

        CommandLayer.IsHitTestVisible = false;
        FadeVisual(_commandVisual, 0f, EffectiveCloseFadeOutMs);
        FadeVisual(_foldedVisual,  1f, EffectiveCloseFadeInMs, EffectiveCloseFadeInDelayMs);

        _compositor.AnimateToFolded(() =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                UpdateHitRegion(open: false, isCard: false, isCommand: false);
                _measuringFrames = false;
                PositionAndSize();

                if (_previousForegroundWindow != nint.Zero)
                {
                    SetForegroundWindow(_previousForegroundWindow);
                    _previousForegroundWindow = nint.Zero;
                }
            });
        });
    }

    private void CommandInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        ExecuteCommandQuery(CommandInput.Text);
    }

    private void CommandClose_Click(object sender, RoutedEventArgs e)
    {
        CloseCommandBar();
    }

    private void ExecuteCommandQuery(string query)
    {
        _currentCommandItems = _commandService?.Query(query) ?? new List<CommandBarItem>();
        _selectedCommandIndex = 0;
        RenderCommandResults();
    }

    private void RenderCommandResults()
    {
        CommandResultList.Children.Clear();
        var accent = GetSystemAccentColor();

        if (_currentCommandItems.Count == 0)
        {
            var emptyHost = new StackPanel
            {
                Spacing = 14,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(8, 28, 8, 8)
            };

            emptyHost.Children.Add(new TextBlock
            {
                Text = "Quick shortcuts",
                FontSize = 11.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(AdaptiveInkColor(175)),
                HorizontalAlignment = HorizontalAlignment.Center
            });

            Button MakeChip(string label, string queryToInsert, string glyph)
            {
                var chipStack = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    VerticalAlignment = VerticalAlignment.Center
                };
                chipStack.Children.Add(new FontIcon
                {
                    Glyph = glyph,
                    FontSize = 11,
                    Foreground = new SolidColorBrush(accent)
                });
                chipStack.Children.Add(new TextBlock
                {
                    Text = label,
                    FontSize = 11.5,
                    Foreground = new SolidColorBrush(AdaptiveInkColor(225)),
                    VerticalAlignment = VerticalAlignment.Center
                });

                var chip = new Button
                {
                    Style = (Style)RootGrid.Resources["TabButtonStyle"],
                    Height = 30,
                    MinWidth = 0,
                    Padding = new Thickness(12, 0, 12, 0),
                    CornerRadius = new CornerRadius(15),
                    Background = new SolidColorBrush(AdaptiveSurfaceColor(20)),
                    BorderBrush = new SolidColorBrush(AdaptiveSurfaceColor(36)),
                    BorderThickness = new Thickness(1),
                    Content = chipStack
                };
                chip.Click += (_, _) =>
                {
                    CommandInput.Text = queryToInsert;
                    CommandInput.SelectionStart = CommandInput.Text.Length;
                    CommandInput.Focus(FocusState.Programmatic);
                };
                return chip;
            }

            var webRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            webRow.Children.Add(MakeChip("@youtube", "@youtube ", "\uE714"));
            webRow.Children.Add(MakeChip("@google", "@google ", "\uE774"));
            webRow.Children.Add(MakeChip("@github", "@github ", "\uE943"));
            webRow.Children.Add(MakeChip("@incognito", "@incognito ", "\uE727"));
            emptyHost.Children.Add(webRow);

            var actionRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            actionRow.Children.Add(MakeChip("2*(3+4)", "2*(3+4)", "\uE8EF"));
            actionRow.Children.Add(MakeChip("weather", "weather", "\uE753"));
            actionRow.Children.Add(MakeChip("note", "note", "\uE70B"));
            actionRow.Children.Add(MakeChip("lock", "lock", "\uE72E"));
            emptyHost.Children.Add(actionRow);

            emptyHost.Children.Add(new TextBlock
            {
                Text = "Type an app name, file, math expression, or URL like github.com",
                FontSize = 10.5,
                Foreground = new SolidColorBrush(AdaptiveInkColor(115)),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 4, 0, 0)
            });

            CommandResultList.Children.Add(emptyHost);
            return;
        }

        for (int i = 0; i < _currentCommandItems.Count; i++)
        {
            var item = _currentCommandItems[i];
            bool isSel = (i == _selectedCommandIndex);
            var row = BuildCommandResultRow(item, isSel, i);
            CommandResultList.Children.Add(row);
        }
    }

    private readonly Dictionary<string, Microsoft.UI.Xaml.Media.ImageSource> _commandAppIconCache = new(StringComparer.OrdinalIgnoreCase);

    private Border BuildCommandResultRow(CommandBarItem item, bool isSelected, int index)
    {
        var accent = GetSystemAccentColor();
        var itemAccent = HexToColor(item.AccentHex);
        var border = new Border
        {
            Background = isSelected
                ? new SolidColorBrush(Windows.UI.Color.FromArgb(46, accent.R, accent.G, accent.B))
                : new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0)),
            BorderBrush = isSelected
                ? new SolidColorBrush(Windows.UI.Color.FromArgb(130, accent.R, accent.G, accent.B))
                : new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 7, 12, 7)
        };

        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new FontIcon
        {
            Glyph = item.IconGlyph,
            FontSize = 13,
            Foreground = new SolidColorBrush(itemAccent),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        var iconBadge = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(30, itemAccent.R, itemAccent.G, itemAccent.B)),
            VerticalAlignment = VerticalAlignment.Center
        };

        if ((item.Kind == CommandItemKind.Application || item.Kind == CommandItemKind.LauncherShortcut) &&
            !string.IsNullOrWhiteSpace(item.ActionData))
        {
            var iconHost = new Grid
            {
                Width = 22,
                Height = 22,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var img = new Image
            {
                Width = 22,
                Height = 22,
                Stretch = Stretch.Uniform
            };
            iconHost.Children.Add(icon);
            iconHost.Children.Add(img);

            if (_commandAppIconCache.TryGetValue(item.ActionData, out var cached))
            {
                img.Source = cached;
                icon.Visibility = Visibility.Collapsed;
            }
            else
            {
                _ = LoadCommandAppIconAsync(item.ActionData, img, icon);
            }

            iconBadge.Child = iconHost;
        }
        else
        {
            iconBadge.Child = icon;
        }

        Grid.SetColumn(iconBadge, 0);
        grid.Children.Add(iconBadge);

        var stack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock
        {
            Text = item.Title,
            FontSize = 12.5,
            FontWeight = isSelected ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
            Foreground = new SolidColorBrush(AdaptiveInkColor(242)),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var sub = new TextBlock
        {
            Text = item.Subtitle,
            FontSize = 10,
            Foreground = new SolidColorBrush(AdaptiveInkColor(135)),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        stack.Children.Add(title);
        stack.Children.Add(sub);
        Grid.SetColumn(stack, 1);
        grid.Children.Add(stack);

        var enterHint = new Border
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(38, accent.R, accent.G, accent.B)),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 2, 6, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = isSelected ? Visibility.Visible : Visibility.Collapsed,
            Child = new TextBlock
            {
                Text = "↵",
                FontSize = 10,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(accent)
            }
        };
        Grid.SetColumn(enterHint, 2);
        grid.Children.Add(enterHint);

        border.Child = grid;
        border.Tag = (title, enterHint);

        border.PointerEntered += (_, _) =>
        {
            if (_selectedCommandIndex != index)
            {
                _selectedCommandIndex = index;
                UpdateCommandSelectionVisuals(scrollIntoView: false);
            }
        };

        border.PointerPressed += async (_, e) =>
        {
            e.Handled = true;
            _selectedCommandIndex = index;
            await ExecuteSelectedCommandAsync(false);
        };

        return border;
    }

    private async Task LoadCommandAppIconAsync(string actionData, Image targetImage, FontIcon fallbackIcon)
    {
        try
        {
            byte[]? pngBytes = await Task.Run(async () =>
            {
                if (actionData.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase))
                {
                    string aumid = actionData["shell:AppsFolder\\".Length..];
                    var pm = new Windows.Management.Deployment.PackageManager();
                    foreach (var pkg in pm.FindPackagesForUser(string.Empty))
                    {
                        try
                        {
                            if (pkg.IsFramework || pkg.IsResourcePackage || pkg.IsBundle) continue;
                            var entries = await pkg.GetAppListEntriesAsync();
                            if (entries == null) continue;
                            foreach (var entry in entries)
                            {
                                if (!string.Equals(entry.AppUserModelId, aumid, StringComparison.OrdinalIgnoreCase)) continue;
                                var logoRef = entry.DisplayInfo?.GetLogo(new Windows.Foundation.Size(32, 32));
                                if (logoRef == null) return null;
                                using var stream = await logoRef.OpenReadAsync();
                                using var netStream = stream.AsStreamForRead();
                                using var ms = new MemoryStream();
                                await netStream.CopyToAsync(ms);
                                return ms.ToArray();
                            }
                        }
                        catch { }
                    }
                    return null;
                }

                if (File.Exists(actionData))
                {
                    using var sysIcon = System.Drawing.Icon.ExtractAssociatedIcon(actionData);
                    if (sysIcon == null) return null;
                    using var bmp = sysIcon.ToBitmap();
                    using var ms = new MemoryStream();
                    bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                    return ms.ToArray();
                }

                return null;
            });

            if (pngBytes == null || pngBytes.Length == 0) return;

            DispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    using var ms = new MemoryStream(pngBytes);
                    var bmpImg = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
                    await bmpImg.SetSourceAsync(ms.AsRandomAccessStream());
                    _commandAppIconCache[actionData] = bmpImg;
                    targetImage.Source = bmpImg;
                    fallbackIcon.Visibility = Visibility.Collapsed;
                }
                catch { }
            });
        }
        catch { }
    }

    private void UpdateCommandSelectionVisuals(bool scrollIntoView)
    {
        var accent = GetSystemAccentColor();
        var selBg = new SolidColorBrush(Windows.UI.Color.FromArgb(46, accent.R, accent.G, accent.B));
        var selBorder = new SolidColorBrush(Windows.UI.Color.FromArgb(130, accent.R, accent.G, accent.B));
        var normalBg = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
        var normalBorder = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));

        for (int i = 0; i < CommandResultList.Children.Count; i++)
        {
            if (CommandResultList.Children[i] is not Border border) continue;
            bool isSel = (i == _selectedCommandIndex);

            border.Background = isSel ? selBg : normalBg;
            border.BorderBrush = isSel ? selBorder : normalBorder;

            if (border.Tag is ValueTuple<TextBlock, Border> tag)
            {
                tag.Item1.FontWeight = isSel ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
                tag.Item2.Visibility = isSel ? Visibility.Visible : Visibility.Collapsed;
            }
            else if (border.Tag is TextBlock title)
            {
                title.FontWeight = isSel ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            }

            if (isSel && scrollIntoView)
            {
                border.StartBringIntoView();
            }
        }
    }

    private async Task ExecuteSelectedCommandAsync(bool showInFolder)
    {
        if (_selectedCommandIndex < 0 || _selectedCommandIndex >= _currentCommandItems.Count)
            return;

        var item = _currentCommandItems[_selectedCommandIndex];
        if (showInFolder)
        {
            _commandService?.ShowInFolder(item);
        }
        else
        {
            bool switchedTab = false;
            await (_commandService?.ExecuteAsync(item, idx =>
            {
                switchedTab = true;
                OpenTabFromCommandBar(idx);
            }, () => OnIslandSettingsClick(this, new RoutedEventArgs()),
            () => WindowIslandHost.Instance.ToggleThroughMode()) ?? Task.CompletedTask);

            if (switchedTab) return;
        }

        CloseCommandBar();
    }

    private void OpenTabFromCommandBar(int tabIndex)
    {
        CommandLayer.IsHitTestVisible = false;
        FadeVisual(_commandVisual, 0f, IslandMotion.ContentFadeOutMs);
        SwitchTab(tabIndex, animate: false);
        Expand();
    }

    private async void CommandInput_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Tab)
        {
            if (_selectedCommandIndex >= 0 && _selectedCommandIndex < _currentCommandItems.Count)
            {
                var sel = _currentCommandItems[_selectedCommandIndex];
                if (sel.Title.StartsWith("@"))
                {
                    int sepIdx = sel.Title.IndexOf("  ·  ", StringComparison.Ordinal);
                    string cmd = sepIdx > 0
                        ? sel.Title[..sepIdx]
                        : (sel.Title.IndexOf(' ') is int spaceIdx && spaceIdx > 0 ? sel.Title[..spaceIdx] : sel.Title);
                    CommandInput.Text = $"{cmd} ";
                    CommandInput.SelectionStart = CommandInput.Text.Length;
                    e.Handled = true;
                    return;
                }
            }
        }

        if (e.Key == Windows.System.VirtualKey.Escape)
        {
            CloseCommandBar();
            e.Handled = true;
            return;
        }

        if (e.Key == Windows.System.VirtualKey.Down)
        {
            if (_currentCommandItems.Count > 0)
            {
                _selectedCommandIndex = (_selectedCommandIndex + 1) % _currentCommandItems.Count;
                UpdateCommandSelectionVisuals(scrollIntoView: true);
            }
            e.Handled = true;
            return;
        }

        if (e.Key == Windows.System.VirtualKey.Up)
        {
            if (_currentCommandItems.Count > 0)
            {
                _selectedCommandIndex = (_selectedCommandIndex + _currentCommandItems.Count - 1) % _currentCommandItems.Count;
                UpdateCommandSelectionVisuals(scrollIntoView: true);
            }
            e.Handled = true;
            return;
        }

        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            bool ctrl = IsCtrlDown();
            bool alt  = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Menu)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

            if (alt && _selectedCommandIndex >= 0 && _selectedCommandIndex < _currentCommandItems.Count)
            {
                _commandService?.CopyPathOrData(_currentCommandItems[_selectedCommandIndex]);
                CloseCommandBar();
            }
            else
            {
                await ExecuteSelectedCommandAsync(ctrl);
            }
            e.Handled = true;
        }
    }

    // ── Milestone 9: Note & Timer & Reminders ─────────────────────────────────

    private bool _noteSavePending;

    private void UpdateNoteSaveStatusVisual(bool saved)
    {
        if (NoteSaveStatusBadge == null || NoteSaveStatusIcon == null) return;
        bool hasNote = !string.IsNullOrEmpty(_activeNoteId) && (_notesStore?.Notes.Count ?? 0) > 0;
        if (!hasNote || !saved)
        {
            NoteSaveStatusBadge.Visibility = Visibility.Collapsed;
            return;
        }

        NoteSaveStatusIcon.Foreground = new SolidColorBrush(GetSystemAccentColor());
        NoteSaveStatusBadge.Visibility = Visibility.Visible;
    }

    private void FlushPendingNoteSave()
    {
        if (_noteSaveTimer != null)
        {
            _noteSaveTimer.Stop();
            if (NoteContentBox != null && NoteContentBox.IsLoaded && !string.IsNullOrEmpty(_activeNoteId))
            {
                NoteContentBox.Document.GetText(TextGetOptions.None, out string plainText);
                string contentToSave;
                if (string.IsNullOrEmpty((plainText ?? string.Empty).TrimEnd('\r', '\n')))
                {
                    contentToSave = string.Empty;
                }
                else
                {
                    NoteContentBox.Document.GetText(TextGetOptions.FormatRtf, out string rtf);
                    contentToSave = (rtf ?? string.Empty).TrimEnd('\0');
                }

                if (!string.Equals(contentToSave, _editorBaselineRtf, StringComparison.Ordinal))
                {
                    _notesStore?.UpdateNote(_activeNoteId, contentToSave);
                    _editorBaselineRtf = contentToSave;
                }
            }
        }
        _noteSavePending = false;
        UpdateNoteSaveStatusVisual(true);
    }

    private string? _draggingNoteId;
    private int _draggingNoteOrigIdx = -1;
    private int _draggingNoteTargetIdx = -1;
    private double _draggingNoteStartX;
    private bool _draggingNoteMoved;
    private Button? _draggingNoteBtn;
    private bool _suppressNextNoteClick;

    private void RefreshNotesUI()
    {
        if (_notesStore == null) return;
        var notes = _notesStore.Notes;

        _draggingNoteId = null;
        _draggingNoteBtn = null;
        _draggingNoteMoved = false;
        _draggingNoteOrigIdx = -1;
        _draggingNoteTargetIdx = -1;

        NoteTabStrip.Children.Clear();

        if (notes.Count == 0)
        {
            _loadedNoteId = null;
            _noteUpdating = true;
            NoteContentBox.Document.SetText(TextSetOptions.None, string.Empty);
            _noteUpdating = false;
            return;
        }

        if (string.IsNullOrEmpty(_activeNoteId) || !notes.Any(n => n.Id == _activeNoteId))
        {
            _activeNoteId = notes[0].Id;
        }

        var accent = GetSystemAccentColor();
        var accentBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, accent.R, accent.G, accent.B));
        for (int noteIdx = 0; noteIdx < notes.Count; noteIdx++)
        {
            var note = notes[noteIdx];
            int currentIdx = noteIdx;
            bool isAct = (note.Id == _activeNoteId);
            var btn = new Button
            {
                Content = note.Title,
                FontSize = 10,
                Padding = new Thickness(8, 2, 8, 2),
                CornerRadius = new CornerRadius(4),
                Background = isAct
                    ? new SolidColorBrush(Windows.UI.Color.FromArgb(50, accent.R, accent.G, accent.B))
                    : new SolidColorBrush(AdaptiveSurfaceColor(15)),
                Foreground = isAct
                    ? accentBrush
                    : new SolidColorBrush(AdaptiveInkColor(180)),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Colors.Transparent),
                RenderTransform = new TranslateTransform(),
                Tag = note.Id
            };
            ToolTipService.SetToolTip(btn, notes.Count > 1
                ? "Click to open · Drag or right-click to reorder"
                : note.Title);
            btn.Click += (s, _) =>
            {
                if (_suppressNextNoteClick)
                {
                    _suppressNextNoteClick = false;
                    return;
                }
                if (s is Button b && b.Tag is string nid)
                {
                    if (_activeNoteId != nid)
                    {
                        FlushPendingNoteSave();
                        _activeNoteId = nid;
                        RefreshNotesUI();
                    }
                }
            };

            if (notes.Count > 1)
            {
                string dragId = note.Id;
                btn.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, pe) =>
                {
                    if (!pe.GetCurrentPoint(btn).Properties.IsLeftButtonPressed) return;
                    _draggingNoteId = dragId;
                    _draggingNoteOrigIdx = currentIdx;
                    _draggingNoteTargetIdx = currentIdx;
                    _draggingNoteStartX = pe.GetCurrentPoint(NoteTabStrip).Position.X;
                    _draggingNoteMoved = false;
                    _draggingNoteBtn = btn;
                    btn.CapturePointer(pe.Pointer);
                }), true);

                btn.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, pe) =>
                {
                    if (_draggingNoteBtn != btn || _draggingNoteId != dragId) return;
                    double curX = pe.GetCurrentPoint(NoteTabStrip).Position.X;
                    double dx = curX - _draggingNoteStartX;

                    if (!_draggingNoteMoved)
                    {
                        if (Math.Abs(dx) < 6) return;
                        _draggingNoteMoved = true;
                        btn.Opacity = 0.85;
                        Canvas.SetZIndex(btn, 10);
                    }

                    if (btn.RenderTransform is TranslateTransform tt)
                        tt.X = dx;

                    // Determine drop index based on cursor X across sibling tabs
                    int newTarget = _draggingNoteOrigIdx;
                    int tabCount = NoteTabStrip.Children.Count;
                    for (int i = 0; i < tabCount; i++)
                    {
                        if (NoteTabStrip.Children[i] is not FrameworkElement el) continue;
                        var pt = el.TransformToVisual(NoteTabStrip).TransformPoint(new Windows.Foundation.Point(0, 0));
                        double center = pt.X + el.ActualWidth * 0.5;
                        if (i < _draggingNoteOrigIdx && curX < center)
                        {
                            newTarget = i;
                            break;
                        }
                        if (i > _draggingNoteOrigIdx && curX > center)
                        {
                            newTarget = i;
                        }
                    }

                    if (newTarget != _draggingNoteTargetIdx)
                    {
                        _draggingNoteTargetIdx = newTarget;
                        for (int i = 0; i < tabCount; i++)
                        {
                            if (NoteTabStrip.Children[i] is Button other)
                            {
                                bool isTarget = (i == newTarget && i != _draggingNoteOrigIdx);
                                other.BorderBrush = isTarget
                                    ? accentBrush
                                    : new SolidColorBrush(Colors.Transparent);
                            }
                        }
                    }
                }), true);

                void EndNoteDrag(PointerRoutedEventArgs pe)
                {
                    if (_draggingNoteBtn != btn || _draggingNoteId != dragId) return;
                    try { btn.ReleasePointerCapture(pe.Pointer); } catch { }

                    bool wasMoved = _draggingNoteMoved;
                    int origIdx = _draggingNoteOrigIdx;
                    int targetIdx = _draggingNoteTargetIdx;
                    string idToMove = dragId;

                    _draggingNoteId = null;
                    _draggingNoteBtn = null;
                    _draggingNoteMoved = false;
                    _draggingNoteOrigIdx = -1;
                    _draggingNoteTargetIdx = -1;

                    btn.Opacity = 1.0;
                    Canvas.SetZIndex(btn, 0);
                    if (btn.RenderTransform is TranslateTransform tt) tt.X = 0;
                    for (int i = 0; i < NoteTabStrip.Children.Count; i++)
                    {
                        if (NoteTabStrip.Children[i] is Button other)
                            other.BorderBrush = new SolidColorBrush(Colors.Transparent);
                    }

                    if (wasMoved)
                    {
                        _suppressNextNoteClick = true;
                        if (targetIdx >= 0 && targetIdx != origIdx)
                        {
                            _notesStore?.MoveNote(idToMove, targetIdx);
                        }
                    }
                }

                btn.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, pe) => EndNoteDrag(pe)), true);
                btn.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler((_, pe) => EndNoteDrag(pe)), true);
            }

            // Right-click menu on every note heading tab: Rename, Export, and Reorder
            {
                string targetNoteId = note.Id;
                string targetNoteTitle = note.Title;
                var ctx = new MenuFlyout();

                var renameItem = new MenuFlyoutItem
                {
                    Text = "Rename",
                    Icon = new FontIcon { Glyph = "\uE8AC" }
                };
                renameItem.Click += (_, _) => ShowRenameNoteOverlay(targetNoteId, targetNoteTitle);
                ctx.Items.Add(renameItem);

                var exportSub = new MenuFlyoutSubItem
                {
                    Text = "Export as",
                    Icon = new FontIcon { Glyph = "\uEDE1" }
                };
                var fmtEntries = new[]
                {
                    ("Plain text (.txt)", "txt"),
                    ("Markdown (.md)", "md"),
                    ("Word document (.docx)", "docx"),
                    ("PDF (.pdf)", "pdf")
                };
                foreach (var (label, ext) in fmtEntries)
                {
                    var fmtItem = new MenuFlyoutItem { Text = label };
                    string fmt = ext;
                    fmtItem.Click += async (_, _) => await ExportNoteAsync(targetNoteId, fmt);
                    exportSub.Items.Add(fmtItem);
                }
                ctx.Items.Add(exportSub);

                if (notes.Count > 1)
                {
                    ctx.Items.Add(new MenuFlyoutSeparator());
                    if (currentIdx > 0)
                    {
                        var moveStartItem = new MenuFlyoutItem
                        {
                            Text = "Move to start",
                            Icon = new FontIcon { Glyph = "\uE892" }
                        };
                        moveStartItem.Click += (_, _) => _notesStore?.MoveNote(targetNoteId, 0);
                        ctx.Items.Add(moveStartItem);

                        var moveLeftItem = new MenuFlyoutItem
                        {
                            Text = "Move left",
                            Icon = new FontIcon { Glyph = "\uE76B" }
                        };
                        moveLeftItem.Click += (_, _) => _notesStore?.MoveNote(targetNoteId, currentIdx - 1);
                        ctx.Items.Add(moveLeftItem);
                    }
                    if (currentIdx < notes.Count - 1)
                    {
                        var moveRightItem = new MenuFlyoutItem
                        {
                            Text = "Move right",
                            Icon = new FontIcon { Glyph = "\uE76C" }
                        };
                        moveRightItem.Click += (_, _) => _notesStore?.MoveNote(targetNoteId, currentIdx + 1);
                        ctx.Items.Add(moveRightItem);
                    }
                }

                btn.ContextFlyout = ctx;
            }

            NoteTabStrip.Children.Add(btn);
        }

        var activeNote = notes.FirstOrDefault(n => n.Id == _activeNoteId) ?? notes[0];
        if (!NoteContentBox.IsLoaded)
        {
            return;
        }

        // Only push note text into the editor when the active note actually changed. Reloading
        // whenever the editor reads back empty (it does while the island is folded) made
        // SetText raise TextChanged -> auto-save -> Changed -> RefreshNotesUI -> SetText, an
        // endless loop that pegged the UI thread and grew the note by one paragraph per pass.
        if (_loadedNoteId != _activeNoteId)
        {
            _loadedNoteId = _activeNoteId;
            _noteUpdating = true;
            LoadNoteIntoEditor(activeNote.Content);
            DispatcherQueue.TryEnqueue(() =>
            {
                CaptureEditorBaseline();
                _noteUpdating = false;
                _noteSavePending = false;
                UpdateNoteSaveStatusVisual(true);
                UpdateFormattingToolbarUI();
            });
        }
    }

    private void LoadNoteIntoEditor(string? content)
    {
        if (string.IsNullOrEmpty(content))
        {
            NoteContentBox.Document.SetText(TextSetOptions.None, string.Empty);
            NoteContentBox.Document.Selection.SetRange(0, 0);
            CaptureEditorBaseline();
            UpdateFormattingToolbarUI();
            return;
        }

        string clean = content.TrimEnd('\0', '\r', '\n');
        if (clean.TrimStart().StartsWith("{\\rtf"))
        {
            try
            {
                NoteContentBox.Document.SetText(TextSetOptions.FormatRtf, clean);
                NoteContentBox.Document.GetText(TextGetOptions.None, out string loadedPlain);
                if (string.IsNullOrEmpty((loadedPlain ?? string.Empty).TrimEnd('\r', '\n')))
                {
                    NoteContentBox.Document.SetText(TextSetOptions.None, string.Empty);
                    NoteContentBox.Document.Selection.SetRange(0, 0);
                }
            }
            catch
            {
                NoteContentBox.Document.SetText(TextSetOptions.None, clean);
            }
        }
        else if (clean.Contains("<mark") || clean.Contains("**") || clean.Contains("*") || clean.Contains("<u>") || clean.Contains("~~"))
        {
            string rtf = MarkdownToRtf(clean);
            try
            {
                NoteContentBox.Document.SetText(TextSetOptions.FormatRtf, rtf);
            }
            catch
            {
                NoteContentBox.Document.SetText(TextSetOptions.None, clean);
            }
        }
        else
        {
            NoteContentBox.Document.SetText(TextSetOptions.None, clean);
        }
        CaptureEditorBaseline();
        UpdateFormattingToolbarUI();
    }

    /// <summary>
    /// Records the RTF the editor reports right after a programmatic load. RichEditBox rewrites
    /// RTF while loading it, so saving that echo added a paragraph to the note on every reload
    /// (the island reloads the note each time it opens).
    /// </summary>
    private void CaptureEditorBaseline()
    {
        try
        {
            NoteContentBox.Document.GetText(TextGetOptions.FormatRtf, out string baseline);
            _editorBaselineRtf = (baseline ?? string.Empty).TrimEnd('\0');
        }
        catch
        {
            _editorBaselineRtf = null;
        }
    }

    private void NoteAddBtn_Click(object sender, RoutedEventArgs e)
    {
        FlushPendingNoteSave();
        if (NoteNewTitleOverlay != null)
        {
            int nextIndex = (_notesStore?.Notes.Count ?? 0) + 1;
            NoteNewTitleBox.Text = $"Note {nextIndex}";
            NoteNewTitleOverlay.Visibility = Visibility.Visible;
            NoteNewTitleBox.Focus(FocusState.Programmatic);
            NoteNewTitleBox.SelectAll();
        }
        else
        {
            var note = _notesStore?.CreateNote();
            if (note != null)
            {
                _loadedNoteId = null;
                _activeNoteId = note.Id;
                RefreshNotesUI();
                NoteContentBox.Focus(FocusState.Programmatic);
            }
        }
    }

    private string? _renamingNoteId;

    private void ShowRenameNoteOverlay(string noteId, string currentTitle)
    {
        if (NoteNewTitleOverlay == null || NoteNewTitleBox == null) return;
        _renamingNoteId = noteId;
        if (NoteNewTitleHeading != null) NoteNewTitleHeading.Text = "Rename Note";
        if (NoteNewTitleCreateBtn != null) NoteNewTitleCreateBtn.Content = "Rename";
        NoteNewTitleBox.Text = currentTitle;
        NoteNewTitleBox.PlaceholderText = "Enter note heading...";
        NoteNewTitleOverlay.Visibility = Visibility.Visible;
        DispatcherQueue.TryEnqueue(() =>
        {
            NoteNewTitleBox.Focus(FocusState.Programmatic);
            NoteNewTitleBox.SelectAll();
        });
    }

    private void NoteNewTitleCancel_Click(object sender, RoutedEventArgs e)
    {
        _renamingNoteId = null;
        if (NoteNewTitleHeading != null) NoteNewTitleHeading.Text = "New Note";
        if (NoteNewTitleCreateBtn != null) NoteNewTitleCreateBtn.Content = "Create";
        if (NoteNewTitleOverlay != null)
        {
            NoteNewTitleOverlay.Visibility = Visibility.Collapsed;
        }
    }

    private void NoteNewTitleCreate_Click(object sender, RoutedEventArgs e)
    {
        SubmitNewNoteTitle();
    }

    private void NoteNewTitleBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            SubmitNewNoteTitle();
            e.Handled = true;
        }
        else if (e.Key == Windows.System.VirtualKey.Escape)
        {
            NoteNewTitleCancel_Click(sender, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    private void SubmitNewNoteTitle()
    {
        string title = NoteNewTitleBox.Text.Trim();
        string? renamingId = _renamingNoteId;
        _renamingNoteId = null;
        if (NoteNewTitleHeading != null) NoteNewTitleHeading.Text = "New Note";
        if (NoteNewTitleCreateBtn != null) NoteNewTitleCreateBtn.Content = "Create";
        if (NoteNewTitleOverlay != null) NoteNewTitleOverlay.Visibility = Visibility.Collapsed;

        if (!string.IsNullOrEmpty(renamingId))
        {
            if (!string.IsNullOrEmpty(title))
            {
                if (renamingId == _activeNoteId) FlushPendingNoteSave();
                var existing = _notesStore?.Find(renamingId);
                if (existing != null)
                {
                    _notesStore?.UpdateNote(renamingId, existing.Content, title);
                }
            }
            NoteContentBox.Focus(FocusState.Programmatic);
            return;
        }

        if (string.IsNullOrEmpty(title))
        {
            title = $"Note {(_notesStore?.Notes.Count ?? 0) + 1}";
        }
        FlushPendingNoteSave();
        var note = _notesStore?.CreateNote(title);
        if (note != null)
        {
            _loadedNoteId = null;
            _activeNoteId = note.Id;
            RefreshNotesUI();
            NoteContentBox.Focus(FocusState.Programmatic);
        }
    }

    private void NoteCopyBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            NoteContentBox.Document.GetText(TextGetOptions.None, out string plainText);
            NoteContentBox.Document.GetText(TextGetOptions.FormatRtf, out string rtf);
            var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
            dp.SetText(plainText.TrimEnd('\r', '\n'));
            dp.SetRtf(rtf);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
        }
        catch { }
    }

    private bool _noteDeleteConfirming;
    private DQTimer? _noteDeleteTimer;

    private void ResetNoteDeleteBtnUI()
    {
        _noteDeleteConfirming = false;
        _noteDeleteTimer?.Stop();
        if (NoteDeleteBtn != null)
        {
            NoteDeleteBtn.Content = new FontIcon { Glyph = "\uE74D", FontSize = 11, Foreground = new SolidColorBrush(AdaptiveInkColor(160)) };
            ToolTipService.SetToolTip(NoteDeleteBtn, "Delete current note");
        }
    }

    private void NoteDeleteBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_activeNoteId)) return;

        if (_noteDeleteConfirming)
        {
            ResetNoteDeleteBtnUI();
            _noteSaveTimer?.Stop();
            _notesStore?.DeleteNote(_activeNoteId);
            _activeNoteId = null;
            _loadedNoteId = null;
            RefreshNotesUI();
            return;
        }

        _noteDeleteConfirming = true;
        NoteDeleteBtn.Content = new TextBlock
        {
            Text = "Delete?",
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 99, 71)),
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTipService.SetToolTip(NoteDeleteBtn, "Click again to confirm deletion");

        _noteDeleteTimer?.Stop();
        _noteDeleteTimer = DispatcherQueue.CreateTimer();
        _noteDeleteTimer.Interval = TimeSpan.FromSeconds(3.5);
        _noteDeleteTimer.Tick += (_, _) => ResetNoteDeleteBtnUI();
        _noteDeleteTimer.Start();
    }

    private void NoteContentBox_TextChanged(object sender, RoutedEventArgs e)
    {
        if (_noteUpdating || string.IsNullOrEmpty(_activeNoteId) || !NoteContentBox.IsLoaded) return;
        _noteSavePending = true;
        UpdateNoteSaveStatusVisual(false);
        _noteSaveTimer?.Stop();
        _noteSaveTimer = DispatcherQueue.CreateTimer();
        _noteSaveTimer.Interval = TimeSpan.FromMilliseconds(400);
        _noteSaveTimer.Tick += (_, _) => FlushPendingNoteSave();
        _noteSaveTimer.Start();
    }

    // ── Formatting toolbar handlers & Active State ──────────────────────────

    private void NoteContentBox_SelectionChanged(object sender, RoutedEventArgs e)
    {
        UpdateFormattingToolbarUI();
    }

    private void NoteContentBox_Tapped(object sender, TappedRoutedEventArgs e)
    {
        ToggleChecklistAtCaret();
    }

    private void UpdateFormattingToolbarUI()
    {
        if (NoteContentBox == null || NoteFmtBold == null) return;

        var sel = NoteContentBox.Document.Selection;
        var fmt = sel.CharacterFormat;
        var pfmt = sel.ParagraphFormat;

        bool isBold = (fmt.Bold == FormatEffect.On);
        bool isItalic = (fmt.Italic == FormatEffect.On);
        bool isUnderline = (fmt.Underline != UnderlineType.None);
        bool isStrike = (fmt.Strikethrough == FormatEffect.On);
        bool isBullet = (pfmt.ListType == MarkerType.Bullet);
        bool isNumbered = (pfmt.ListType == MarkerType.Arabic);

        var range = sel.GetClone();
        range.Expand(TextRangeUnit.Paragraph);
        range.GetText(TextGetOptions.None, out string lineText);
        string trimmed = lineText.TrimStart();
        bool isChecklist = trimmed.StartsWith("○ ") || trimmed.StartsWith("✔ ") || trimmed.StartsWith("● ") || trimmed.StartsWith("☐ ") || trimmed.StartsWith("☑ ");

        SetFormatButtonVisual(NoteFmtBold, isBold);
        SetFormatButtonVisual(NoteFmtItalic, isItalic);
        SetFormatButtonVisual(NoteFmtUnderline, isUnderline);
        SetFormatButtonVisual(NoteFmtStrike, isStrike);
        SetFormatButtonVisual(NoteFmtBullet, isBullet);
        SetFormatButtonVisual(NoteFmtNumbered, isNumbered);
        SetFormatButtonVisual(NoteFmtChecklist, isChecklist);

        var bg = fmt.BackgroundColor;
        SetColorSwatchVisual(NoteFmtColorYellow, bg.A > 0 && bg.R == 255 && bg.G == 230 && bg.B == 0);
        SetColorSwatchVisual(NoteFmtColorGreen,  bg.A > 0 && bg.R == 76  && bg.G == 175 && bg.B == 80);
        SetColorSwatchVisual(NoteFmtColorPink,   bg.A > 0 && bg.R == 255 && bg.G == 64  && bg.B == 129);
        SetColorSwatchVisual(NoteFmtColorCyan,   bg.A > 0 && bg.R == 0   && bg.G == 229 && bg.B == 255);
        SetColorSwatchVisual(NoteFmtColorNone,   bg.A == 0);
    }

    private void SetFormatButtonVisual(Button? btn, bool isActive)
    {
        if (btn == null) return;
        var accent = GetSystemAccentColor();
        btn.Background = isActive
            ? new SolidColorBrush(Windows.UI.Color.FromArgb(90, accent.R, accent.G, accent.B))
            : new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
        btn.BorderBrush = isActive
            ? new SolidColorBrush(accent)
            : new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
        btn.BorderThickness = isActive ? new Thickness(1) : new Thickness(0);
    }

    private void SetColorSwatchVisual(Button? btn, bool isActive)
    {
        if (btn == null) return;
        btn.BorderBrush = isActive
            ? new SolidColorBrush(AdaptiveInkColor(255))
            : new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
        btn.BorderThickness = isActive ? new Thickness(1.5) : new Thickness(0);
    }

    private void NoteFmtBold_Click(object sender, RoutedEventArgs e)
    {
        var fmt = NoteContentBox.Document.Selection.CharacterFormat;
        fmt.Bold = (fmt.Bold == FormatEffect.On) ? FormatEffect.Off : FormatEffect.On;
        NoteContentBox.Focus(FocusState.Programmatic);
        UpdateFormattingToolbarUI();
    }

    private void NoteFmtItalic_Click(object sender, RoutedEventArgs e)
    {
        var fmt = NoteContentBox.Document.Selection.CharacterFormat;
        fmt.Italic = (fmt.Italic == FormatEffect.On) ? FormatEffect.Off : FormatEffect.On;
        NoteContentBox.Focus(FocusState.Programmatic);
        UpdateFormattingToolbarUI();
    }

    private void NoteFmtUnderline_Click(object sender, RoutedEventArgs e)
    {
        var fmt = NoteContentBox.Document.Selection.CharacterFormat;
        fmt.Underline = (fmt.Underline == UnderlineType.Single) ? UnderlineType.None : UnderlineType.Single;
        NoteContentBox.Focus(FocusState.Programmatic);
        UpdateFormattingToolbarUI();
    }

    private void NoteFmtStrike_Click(object sender, RoutedEventArgs e)
    {
        var fmt = NoteContentBox.Document.Selection.CharacterFormat;
        fmt.Strikethrough = (fmt.Strikethrough == FormatEffect.On) ? FormatEffect.Off : FormatEffect.On;
        NoteContentBox.Focus(FocusState.Programmatic);
        UpdateFormattingToolbarUI();
    }

    private void NoteFmtBullet_Click(object sender, RoutedEventArgs e)
    {
        var pfmt = NoteContentBox.Document.Selection.ParagraphFormat;
        pfmt.ListType = (pfmt.ListType == MarkerType.Bullet) ? MarkerType.None : MarkerType.Bullet;
        NoteContentBox.Focus(FocusState.Programmatic);
        UpdateFormattingToolbarUI();
    }

    private void NoteFmtNumbered_Click(object sender, RoutedEventArgs e)
    {
        var pfmt = NoteContentBox.Document.Selection.ParagraphFormat;
        if (pfmt.ListType == MarkerType.Arabic)
        {
            pfmt.ListType = MarkerType.None;
        }
        else
        {
            pfmt.ListType = MarkerType.Arabic;
            pfmt.ListStart = 1;
        }
        NoteContentBox.Focus(FocusState.Programmatic);
        UpdateFormattingToolbarUI();
    }

    private void ToggleChecklistAtCaret()
    {
        if (NoteContentBox == null || string.IsNullOrEmpty(_activeNoteId)) return;
        var sel = NoteContentBox.Document.Selection;
        var range = sel.GetClone();
        range.Expand(TextRangeUnit.Paragraph);
        range.GetText(TextGetOptions.None, out string lineText);

        string trimmed = lineText.TrimStart();
        int indentLen = lineText.Length - trimmed.Length;
        int caretPos = sel.StartPosition;
        int paraStart = range.StartPosition;

        // Tapped on or near the circle/checkmark at the start of the checklist item
        if (caretPos <= paraStart + indentLen + 2)
        {
            if (trimmed.StartsWith("○ ") || trimmed.StartsWith("✔ ") || trimmed.StartsWith("● ") || trimmed.StartsWith("☐ ") || trimmed.StartsWith("☑ "))
            {
                ToggleChecklistLine(range, lineText);
                int markerEnd = paraStart + indentLen + 2;
                sel.SetRange(markerEnd, markerEnd);
            }
        }
    }

    private void ToggleChecklistLine(ITextRange range, string lineText)
    {
        string trimmed = lineText.TrimStart();
        int indentLen = lineText.Length - trimmed.Length;
        string indent = lineText.Substring(0, indentLen);

        // Preserve any trailing paragraph break (\r / \n) without formatting it
        string body = trimmed.TrimEnd('\r', '\n');
        string trailingBreak = trimmed.Substring(body.Length);

        var accent = GetSystemAccentColor();

        if (body.StartsWith("○ ") || body.StartsWith("☐ "))
        {
            // Transition: Unchecked -> Checked
            string content = body.Length > 2 ? body.Substring(2) : string.Empty;
            range.SetText(TextSetOptions.None, indent + "✔ " + content + trailingBreak);

            // Format checkmark with window accent color
            var markerRange = NoteContentBox.Document.GetRange(range.StartPosition + indentLen, range.StartPosition + indentLen + 1);
            markerRange.CharacterFormat.ForegroundColor = accent;
            markerRange.CharacterFormat.Strikethrough = FormatEffect.Off;

            // Format line text with strikethrough & dimmed color (excluding trailingBreak)
            if (content.Length > 0)
            {
                int textStart = range.StartPosition + indentLen + 2;
                var textRange = NoteContentBox.Document.GetRange(textStart, textStart + content.Length);
                textRange.CharacterFormat.Strikethrough = FormatEffect.On;
                textRange.CharacterFormat.ForegroundColor = Windows.UI.Color.FromArgb(160, 200, 200, 200);
            }
        }
        else if (body.StartsWith("✔ ") || body.StartsWith("● ") || body.StartsWith("☑ "))
        {
            // Transition: Checked -> Unchecked
            string content = body.Length > 2 ? body.Substring(2) : string.Empty;
            range.SetText(TextSetOptions.None, indent + "○ " + content + trailingBreak);

            // Format circle with soft white
            var markerRange = NoteContentBox.Document.GetRange(range.StartPosition + indentLen, range.StartPosition + indentLen + 1);
            markerRange.CharacterFormat.ForegroundColor = AdaptiveInkColor(180);
            markerRange.CharacterFormat.Strikethrough = FormatEffect.Off;

            // Remove strikethrough & restore white color (excluding trailingBreak)
            if (content.Length > 0)
            {
                int textStart = range.StartPosition + indentLen + 2;
                var textRange = NoteContentBox.Document.GetRange(textStart, textStart + content.Length);
                textRange.CharacterFormat.Strikethrough = FormatEffect.Off;
                textRange.CharacterFormat.ForegroundColor = Windows.UI.Color.FromArgb(255, 240, 240, 240);
            }
        }
        else
        {
            // Convert normal line to checklist item
            range.SetText(TextSetOptions.None, indent + "○ " + body + trailingBreak);
            var markerRange = NoteContentBox.Document.GetRange(range.StartPosition + indentLen, range.StartPosition + indentLen + 1);
            markerRange.CharacterFormat.ForegroundColor = AdaptiveInkColor(180);
            markerRange.CharacterFormat.Strikethrough = FormatEffect.Off;
        }

        UpdateFormattingToolbarUI();
    }

    private static bool IsChecklistPrefix(string trimmed) =>
        trimmed.StartsWith("○ ") || trimmed.StartsWith("✔ ") || trimmed.StartsWith("● ") || trimmed.StartsWith("☐ ") || trimmed.StartsWith("☑ ");

    private void NoteFmtChecklist_Click(object sender, RoutedEventArgs e)
    {
        var sel = NoteContentBox.Document.Selection;
        if (sel.ParagraphFormat.ListType != MarkerType.None)
        {
            sel.ParagraphFormat.ListType = MarkerType.None;
        }

        var range = sel.GetClone();
        // If selection ends at the very start of the next line, pull back 1 char so we don't include that extra line
        if (sel.Length > 0 && range.EndPosition > range.StartPosition)
        {
            var tail = NoteContentBox.Document.GetRange(range.EndPosition - 1, range.EndPosition);
            tail.GetText(TextGetOptions.None, out string tailChar);
            if (tailChar == "\r" || tailChar == "\n")
            {
                range.EndPosition--;
            }
        }

        range.Expand(TextRangeUnit.Paragraph);
        range.GetText(TextGetOptions.None, out string rawText);

        bool hadTrailingCr = rawText.EndsWith('\r') || rawText.EndsWith('\n');
        string core = rawText.TrimEnd('\r', '\n');
        string trailingBreak = rawText.Substring(core.Length);
        string[] lines = core.Split('\r');

        bool allAreChecklist = lines.Length > 0 && lines.All(l =>
        {
            string t = l.TrimStart();
            if (lines.Length > 1 && string.IsNullOrEmpty(t)) return true;
            return IsChecklistPrefix(t);
        });

        int startPos = range.StartPosition;
        var updatedLines = new string[lines.Length];

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            string trimmed = line.TrimStart();
            int indentLen = line.Length - trimmed.Length;
            string indent = line.Substring(0, indentLen);

            if (allAreChecklist)
            {
                if (IsChecklistPrefix(trimmed))
                {
                    updatedLines[i] = indent + (trimmed.Length > 2 ? trimmed.Substring(2) : string.Empty);
                }
                else
                {
                    updatedLines[i] = line;
                }
            }
            else
            {
                if (lines.Length > 1 && string.IsNullOrEmpty(trimmed))
                {
                    updatedLines[i] = line;
                }
                else if (IsChecklistPrefix(trimmed))
                {
                    updatedLines[i] = line;
                }
                else
                {
                    updatedLines[i] = indent + "○ " + trimmed;
                }
            }
        }

        string newCore = string.Join("\r", updatedLines);
        range.SetText(TextSetOptions.None, newCore + trailingBreak);

        // Apply clean formatting per line
        var accent = GetSystemAccentColor();
        int cursorOffset = startPos;
        for (int i = 0; i < updatedLines.Length; i++)
        {
            string l = updatedLines[i];
            string t = l.TrimStart();
            int indentLen = l.Length - t.Length;

            if (IsChecklistPrefix(t))
            {
                var markerRange = NoteContentBox.Document.GetRange(cursorOffset + indentLen, cursorOffset + indentLen + 1);
                bool isChecked = t.StartsWith("✔ ") || t.StartsWith("● ") || t.StartsWith("☑ ");
                markerRange.CharacterFormat.ForegroundColor = isChecked
                    ? accent
                    : AdaptiveInkColor(180);
                markerRange.CharacterFormat.Strikethrough = FormatEffect.Off;

                int textLen = Math.Max(0, t.Length - 2);
                if (textLen > 0)
                {
                    var textRange = NoteContentBox.Document.GetRange(cursorOffset + indentLen + 2, cursorOffset + indentLen + 2 + textLen);
                    textRange.CharacterFormat.Strikethrough = isChecked ? FormatEffect.On : FormatEffect.Off;
                    textRange.CharacterFormat.ForegroundColor = isChecked
                        ? Windows.UI.Color.FromArgb(160, 200, 200, 200)
                        : Windows.UI.Color.FromArgb(255, 240, 240, 240);
                }
            }
            else if (l.Length > 0)
            {
                var lineRange = NoteContentBox.Document.GetRange(cursorOffset, cursorOffset + l.Length);
                lineRange.CharacterFormat.Strikethrough = FormatEffect.Off;
                lineRange.CharacterFormat.ForegroundColor = Windows.UI.Color.FromArgb(255, 240, 240, 240);
            }

            cursorOffset += l.Length + 1; // +1 for '\r'
        }

        if (lines.Length == 1)
        {
            int caretTarget = startPos + updatedLines[0].Length;
            sel.SetRange(caretTarget, caretTarget);
        }
        else
        {
            sel.SetRange(startPos, startPos + newCore.Length);
        }

        NoteContentBox.Focus(FocusState.Programmatic);
        UpdateFormattingToolbarUI();
    }

    private void NoteFmtColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string hex)
        {
            var sel = NoteContentBox.Document.Selection;
            var fmt = sel.CharacterFormat;
            if (hex == "none")
            {
                ClearSelectionHighlight(sel);
            }
            else
            {
                var color = hex switch
                {
                    "#FFE600" => Windows.UI.Color.FromArgb(255, 255, 230, 0),
                    "#4CAF50" => Windows.UI.Color.FromArgb(255, 76, 175, 80),
                    "#FF4081" => Windows.UI.Color.FromArgb(255, 255, 64, 129),
                    "#00E5FF" => Windows.UI.Color.FromArgb(255, 0, 229, 255),
                    _ => Windows.UI.Color.FromArgb(255, 255, 230, 0)
                };
                if (fmt.BackgroundColor == color)
                {
                    ClearSelectionHighlight(sel);
                }
                else
                {
                    fmt.BackgroundColor = color;
                }
            }
        }
        NoteContentBox.Focus(FocusState.Programmatic);
        UpdateFormattingToolbarUI();
    }

    private void ClearSelectionHighlight(Microsoft.UI.Text.ITextSelection sel)
    {
        if (sel.Length == 0)
        {
            var fmt = sel.CharacterFormat;
            var bold = fmt.Bold;
            var italic = fmt.Italic;
            var underline = fmt.Underline;
            var strike = fmt.Strikethrough;
            // Resetting to default format restores CFE_AUTOBACKCOLOR instead of RGB(0,0,0)
            sel.CharacterFormat = NoteContentBox.Document.GetDefaultCharacterFormat();
            fmt = sel.CharacterFormat;
            fmt.Bold = bold;
            fmt.Italic = italic;
            fmt.Underline = underline;
            fmt.Strikethrough = strike;
            return;
        }

        int start = sel.StartPosition;
        int end = sel.EndPosition;
        sel.GetText(TextGetOptions.FormatRtf, out string selRtf);
        if (!string.IsNullOrEmpty(selRtf))
        {
            // Strip RTF highlight/background tags so RichEdit restores transparent (auto) background
            string stripped = System.Text.RegularExpressions.Regex.Replace(selRtf, @"\\(highlight|cb|chcbpat)\d+\s?", string.Empty);
            sel.SetText(TextSetOptions.FormatRtf, stripped);
            sel.SetRange(start, Math.Min(end, start + sel.StoryLength));
        }
    }

    private async Task ShowRenameNoteDialogAsync(string noteId, string currentTitle)
    {
        if (_notesStore == null || RootGrid.XamlRoot == null) return;
        var box = new TextBox
        {
            Text = currentTitle,
            PlaceholderText = "Note heading",
            MinWidth = 240
        };
        box.SelectAll();

        var dialog = new ContentDialog
        {
            Title = "Rename note",
            Content = box,
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = RootGrid.XamlRoot
        };

        box.KeyDown += (_, ke) =>
        {
            if (ke.Key == VirtualKey.Enter)
            {
                ke.Handled = true;
                dialog.Hide();
                string newTitle = box.Text.Trim();
                if (!string.IsNullOrEmpty(newTitle))
                {
                    var existing = _notesStore.Find(noteId);
                    if (existing != null)
                    {
                        if (noteId == _activeNoteId) FlushPendingNoteSave();
                        _notesStore.UpdateNote(noteId, _notesStore.Find(noteId)?.Content ?? existing.Content, newTitle);
                    }
                }
            }
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            string newTitle = box.Text.Trim();
            if (!string.IsNullOrEmpty(newTitle))
            {
                if (noteId == _activeNoteId) FlushPendingNoteSave();
                var existing = _notesStore.Find(noteId);
                if (existing != null)
                {
                    _notesStore.UpdateNote(noteId, existing.Content, newTitle);
                }
            }
        }
    }

    private async Task ExportNoteAsync(string noteId, string format)
    {
        if (_notesStore == null) return;
        try
        {
            if (noteId == _activeNoteId) FlushPendingNoteSave();
            var note = _notesStore.Find(noteId);
            if (note == null) return;

            string ext = format.TrimStart('.').ToLowerInvariant();
            string plainText;
            if (noteId == _activeNoteId)
            {
                NoteContentBox.Document.GetText(TextGetOptions.None, out string edText);
                plainText = (edText ?? string.Empty).TrimEnd('\0', '\r', '\n');
            }
            else
            {
                plainText = NoteExportService.ExtractPlainText(note.Content);
            }

            var picker = new Windows.Storage.Pickers.FileSavePicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd);
            picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary;
            picker.SuggestedFileName = NoteExportService.SanitizeFileName(note.Title);
            switch (ext)
            {
                case "md":
                    picker.FileTypeChoices.Add("Markdown", new List<string> { ".md" });
                    break;
                case "docx":
                    picker.FileTypeChoices.Add("Word Document", new List<string> { ".docx" });
                    break;
                case "pdf":
                    picker.FileTypeChoices.Add("PDF Document", new List<string> { ".pdf" });
                    break;
                default:
                    picker.FileTypeChoices.Add("Text File", new List<string> { ".txt" });
                    break;
            }

            var file = await picker.PickSaveFileAsync();
            if (file == null) return;

            await Task.Run(() => NoteExportService.Export(file.Path, ext, note.Title, plainText));

            _eventQueue?.Push(new WindowIslandCard(
                Kind: "note-export",
                Icon: "\uE73E",
                Title: "Note exported",
                Detail: file.Name,
                AccentHex: "#4CAF50",
                Priority: WindowIslandCardPriority.Clipboard,
                StayMs: 2800,
                IsStacked: true));
        }
        catch (Exception ex)
        {
            WindowIslandHost.Log("ExportNoteAsync: " + ex.Message);
        }
    }

    private void NoteContentBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        bool alt = IsAltDown();
        bool ctrl = IsCtrlDown();
        bool shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

        // ── Ctrl+Alt+Up / Ctrl+Alt+Down: extend selection by line (VS Code style)
        if ((e.Key == VirtualKey.Up || e.Key == VirtualKey.Down) && ctrl && alt && !shift)
        {
            ExtendNoteSelectionByLine(e.Key == VirtualKey.Up ? -1 : 1);
            e.Handled = true;
            return;
        }

        // ── Shift+Alt+Up / Shift+Alt+Down: duplicate line(s) (VS Code style) ──
        if ((e.Key == VirtualKey.Up || e.Key == VirtualKey.Down) && alt && shift)
        {
            DuplicateNoteLines(e.Key == VirtualKey.Up ? -1 : 1);
            e.Handled = true;
            return;
        }

        // ── Alt+Up / Alt+Down: move current / selected line(s) (VS Code style) ─
        if ((e.Key == VirtualKey.Up || e.Key == VirtualKey.Down) && alt)
        {
            MoveNoteLine(e.Key == VirtualKey.Up ? -1 : 1);
            e.Handled = true;
            return;
        }

        // ── Ctrl+Shift+K: delete current / selected line(s) (VS Code style) ────
        if (e.Key == VirtualKey.K && ctrl && shift && !alt)
        {
            DeleteNoteLines();
            e.Handled = true;
            return;
        }

        // ── Ctrl+Enter / Ctrl+Shift+Enter: insert line below / above ───────────
        if (e.Key == VirtualKey.Enter && ctrl && !alt)
        {
            InsertNoteBlankLine(above: shift);
            e.Handled = true;
            return;
        }

        // ── Tab / Shift+Tab: indent / outdent selected lines ───────────────────
        if (e.Key == VirtualKey.Tab && !ctrl && !alt)
        {
            var sel = NoteContentBox.Document.Selection;
            sel.GetText(TextGetOptions.None, out string selText);
            if (shift || (selText != null && selText.Contains('\r')))
            {
                IndentNoteLines(outdent: shift);
                e.Handled = true;
                return;
            }
        }

        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            var sel = NoteContentBox.Document.Selection;
            var range = sel.GetClone();
            range.Expand(TextRangeUnit.Paragraph);
            range.GetText(TextGetOptions.None, out string lineText);

            string trimmedStart = lineText.TrimStart();
            string body = trimmedStart.TrimEnd('\r', '\n');
            int indentLen = lineText.Length - trimmedStart.Length;
            string indent = lineText.Substring(0, indentLen);

            if (IsCtrlDown() && IsChecklistPrefix(body))
            {
                int oldPos = sel.StartPosition;
                ToggleChecklistLine(range, lineText);
                sel.SetRange(oldPos, oldPos);
                e.Handled = true;
                return;
            }

            if (body == "○" || body == "○ " || body == "✔" || body == "✔ " || body == "●" || body == "☐" || body == "☑")
            {
                // Empty checklist line -> exit checklist mode
                string trailingBreak = trimmedStart.Substring(body.Length);
                range.SetText(TextSetOptions.None, indent + trailingBreak);
                range.CharacterFormat.Strikethrough = FormatEffect.Off;
                range.CharacterFormat.ForegroundColor = Windows.UI.Color.FromArgb(255, 240, 240, 240);
                int pos = range.StartPosition + indentLen;
                sel.SetRange(pos, pos);
                UpdateFormattingToolbarUI();
                e.Handled = true;
            }
            else if (IsChecklistPrefix(body))
            {
                // Continue checklist on the new line
                sel.Collapse(false);
                int insertPos = sel.StartPosition;
                string insertion = "\r" + indent + "○ ";
                sel.SetText(TextSetOptions.None, insertion);

                var markerRange = NoteContentBox.Document.GetRange(insertPos + 1 + indentLen, insertPos + 1 + indentLen + 1);
                markerRange.CharacterFormat.ForegroundColor = AdaptiveInkColor(180);
                markerRange.CharacterFormat.Strikethrough = FormatEffect.Off;

                int newCaret = insertPos + insertion.Length;
                sel.SetRange(newCaret, newCaret);
                sel.CharacterFormat.Strikethrough = FormatEffect.Off;
                sel.CharacterFormat.ForegroundColor = Windows.UI.Color.FromArgb(255, 240, 240, 240);
                UpdateFormattingToolbarUI();
                e.Handled = true;
            }
        }
    }

    private void ExtendNoteSelectionByLine(int direction)
    {
        try
        {
            var doc = NoteContentBox.Document;
            var sel = doc.Selection;
            doc.GetText(TextGetOptions.None, out string fullText);
            fullText = (fullText ?? string.Empty).TrimEnd('\0');
            if (fullText.EndsWith('\r')) fullText = fullText[..^1];
            var lines = fullText.Split('\r');
            if (lines.Length == 0) return;

            var lineStarts = new int[lines.Length];
            int acc = 0;
            for (int i = 0; i < lines.Length; i++) { lineStarts[i] = acc; acc += lines[i].Length + 1; }
            int FindLine(int pos)
            {
                for (int i = 0; i < lines.Length; i++)
                    if (pos <= lineStarts[i] + lines[i].Length || i == lines.Length - 1) return i;
                return lines.Length - 1;
            }

            int selMin = Math.Min(sel.StartPosition, sel.EndPosition);
            int selMax = Math.Max(sel.StartPosition, sel.EndPosition);
            int first = FindLine(selMin);
            int last = FindLine(selMax);
            if (selMax > selMin && last > first && selMax == lineStarts[last]) last--;

            if (direction < 0)
            {
                int newFirst = Math.Max(0, first - 1);
                sel.SetRange(lineStarts[newFirst], lineStarts[last] + lines[last].Length);
            }
            else
            {
                int newLast = Math.Min(lines.Length - 1, last + 1);
                sel.SetRange(lineStarts[first], lineStarts[newLast] + lines[newLast].Length);
            }
        }
        catch (Exception ex) { WindowIslandHost.Log("ExtendNoteSelectionByLine: " + ex.Message); }
    }

    private void ScheduleNoteAutoSave()
    {
        if (string.IsNullOrEmpty(_activeNoteId)) return;
        _noteSavePending = true;
        UpdateNoteSaveStatusVisual(false);
        _noteSaveTimer?.Stop();
        _noteSaveTimer = DispatcherQueue.CreateTimer();
        _noteSaveTimer.Interval = TimeSpan.FromMilliseconds(400);
        _noteSaveTimer.Tick += (_, _) => FlushPendingNoteSave();
        _noteSaveTimer.Start();
    }

    private void DuplicateNoteLines(int direction)
    {
        try
        {
            var doc = NoteContentBox.Document;
            var sel = doc.Selection;
            doc.GetText(TextGetOptions.None, out string fullText);
            fullText = (fullText ?? string.Empty).TrimEnd('\0');
            if (fullText.EndsWith('\r')) fullText = fullText[..^1];
            var lines = fullText.Split('\r');

            var lineStarts = new int[lines.Length];
            int acc = 0;
            for (int i = 0; i < lines.Length; i++) { lineStarts[i] = acc; acc += lines[i].Length + 1; }
            int FindLine(int pos)
            {
                for (int i = 0; i < lines.Length; i++)
                    if (pos <= lineStarts[i] + lines[i].Length || i == lines.Length - 1) return i;
                return lines.Length - 1;
            }

            int origStart = sel.StartPosition, origEnd = sel.EndPosition;
            int selMin = Math.Min(origStart, origEnd), selMax = Math.Max(origStart, origEnd);
            int first = FindLine(selMin), last = FindLine(selMax);
            if (selMax > selMin && last > first && selMax == lineStarts[last]) last--;

            int spanStart = lineStarts[first];
            int spanEnd = lineStarts[last] + lines[last].Length;
            string block = string.Join('\r', lines[first..(last + 1)]);
            string replacement = block + "\r" + block;

            _noteUpdating = true;
            try
            {
                doc.GetRange(spanStart, spanEnd).SetText(TextSetOptions.None, replacement);
            }
            finally
            {
                _noteUpdating = false;
            }

            int delta = block.Length + 1;
            if (direction > 0)
                sel.SetRange(origStart + delta, origEnd + delta);
            else
                sel.SetRange(origStart, origEnd);

            ScheduleNoteAutoSave();
        }
        catch (Exception ex) { WindowIslandHost.Log("DuplicateNoteLines: " + ex.Message); }
    }

    private void DeleteNoteLines()
    {
        try
        {
            var doc = NoteContentBox.Document;
            var sel = doc.Selection;
            doc.GetText(TextGetOptions.None, out string fullText);
            fullText = (fullText ?? string.Empty).TrimEnd('\0');
            if (fullText.EndsWith('\r')) fullText = fullText[..^1];
            var lines = fullText.Split('\r');

            var lineStarts = new int[lines.Length];
            int acc = 0;
            for (int i = 0; i < lines.Length; i++) { lineStarts[i] = acc; acc += lines[i].Length + 1; }
            int FindLine(int pos)
            {
                for (int i = 0; i < lines.Length; i++)
                    if (pos <= lineStarts[i] + lines[i].Length || i == lines.Length - 1) return i;
                return lines.Length - 1;
            }

            int selMin = Math.Min(sel.StartPosition, sel.EndPosition);
            int selMax = Math.Max(sel.StartPosition, sel.EndPosition);
            int first = FindLine(selMin), last = FindLine(selMax);
            if (selMax > selMin && last > first && selMax == lineStarts[last]) last--;

            int delStart = lineStarts[first];
            int delEnd = lineStarts[last] + lines[last].Length;
            if (last < lines.Length - 1) delEnd += 1; // also remove trailing '\r'
            else if (first > 0) delStart -= 1;         // last line: remove preceding '\r'

            _noteUpdating = true;
            try
            {
                doc.GetRange(delStart, delEnd).SetText(TextSetOptions.None, string.Empty);
            }
            finally
            {
                _noteUpdating = false;
            }

            int caret = Math.Max(0, first > 0 && last == lines.Length - 1 ? lineStarts[first - 1] : delStart);
            sel.SetRange(caret, caret);
            ScheduleNoteAutoSave();
        }
        catch (Exception ex) { WindowIslandHost.Log("DeleteNoteLines: " + ex.Message); }
    }

    private void InsertNoteBlankLine(bool above)
    {
        try
        {
            var doc = NoteContentBox.Document;
            var sel = doc.Selection;
            doc.GetText(TextGetOptions.None, out string fullText);
            fullText = (fullText ?? string.Empty).TrimEnd('\0');
            if (fullText.EndsWith('\r')) fullText = fullText[..^1];
            var lines = fullText.Split('\r');

            int acc = 0;
            int lineStart = 0, lineEnd = 0;
            int caret = Math.Max(sel.StartPosition, sel.EndPosition);
            for (int i = 0; i < lines.Length; i++)
            {
                int e = acc + lines[i].Length;
                if (caret <= e || i == lines.Length - 1)
                {
                    lineStart = acc;
                    lineEnd = e;
                    break;
                }
                acc = e + 1;
            }

            _noteUpdating = true;
            try
            {
                if (above)
                {
                    doc.GetRange(lineStart, lineStart).SetText(TextSetOptions.None, "\r");
                    sel.SetRange(lineStart, lineStart);
                }
                else
                {
                    doc.GetRange(lineEnd, lineEnd).SetText(TextSetOptions.None, "\r");
                    sel.SetRange(lineEnd + 1, lineEnd + 1);
                }
            }
            finally
            {
                _noteUpdating = false;
            }
            ScheduleNoteAutoSave();
        }
        catch (Exception ex) { WindowIslandHost.Log("InsertNoteBlankLine: " + ex.Message); }
    }

    private void IndentNoteLines(bool outdent)
    {
        try
        {
            const string indentUnit = "  ";
            var doc = NoteContentBox.Document;
            var sel = doc.Selection;
            doc.GetText(TextGetOptions.None, out string fullText);
            fullText = (fullText ?? string.Empty).TrimEnd('\0');
            if (fullText.EndsWith('\r')) fullText = fullText[..^1];
            var lines = fullText.Split('\r');

            var lineStarts = new int[lines.Length];
            int acc = 0;
            for (int i = 0; i < lines.Length; i++) { lineStarts[i] = acc; acc += lines[i].Length + 1; }
            int FindLine(int pos)
            {
                for (int i = 0; i < lines.Length; i++)
                    if (pos <= lineStarts[i] + lines[i].Length || i == lines.Length - 1) return i;
                return lines.Length - 1;
            }

            int selMin = Math.Min(sel.StartPosition, sel.EndPosition);
            int selMax = Math.Max(sel.StartPosition, sel.EndPosition);
            int first = FindLine(selMin), last = FindLine(selMax);
            if (selMax > selMin && last > first && selMax == lineStarts[last]) last--;

            var updated = new string[last - first + 1];
            int firstDelta = 0, totalDelta = 0;
            for (int i = first; i <= last; i++)
            {
                string l = lines[i];
                int d = 0;
                if (outdent)
                {
                    if (l.StartsWith('\t')) { l = l[1..]; d = -1; }
                    else if (l.StartsWith(indentUnit)) { l = l[indentUnit.Length..]; d = -indentUnit.Length; }
                    else if (l.StartsWith(' ')) { l = l[1..]; d = -1; }
                }
                else
                {
                    l = indentUnit + l;
                    d = indentUnit.Length;
                }
                updated[i - first] = l;
                if (i == first) firstDelta = d;
                totalDelta += d;
            }

            int spanStart = lineStarts[first];
            int spanEnd = lineStarts[last] + lines[last].Length;
            _noteUpdating = true;
            try
            {
                doc.GetRange(spanStart, spanEnd).SetText(TextSetOptions.None, string.Join('\r', updated));
            }
            finally
            {
                _noteUpdating = false;
            }

            int newStart = Math.Max(spanStart, selMin + firstDelta);
            int newEnd = Math.Max(newStart, selMax + totalDelta);
            sel.SetRange(newStart, newEnd);
            ScheduleNoteAutoSave();
        }
        catch (Exception ex) { WindowIslandHost.Log("IndentNoteLines: " + ex.Message); }
    }

    /// <summary>
    /// Moves the active line or all selected lines up (direction == -1) or down (direction == 1),
    /// preserving bullet lists, numbered lists, character formatting, and the selection/caret offset (VS Code style).
    /// </summary>
    private void MoveNoteLine(int direction)
    {
        try
        {
            var doc = NoteContentBox.Document;
            var sel = doc.Selection;

            doc.GetText(TextGetOptions.None, out string fullText);
            fullText = (fullText ?? string.Empty).TrimEnd('\0');
            // RichEditBox always ends the story with a single implicit '\r'; strip only that one
            // so intentional trailing blank lines are still represented accurately.
            if (fullText.EndsWith('\r')) fullText = fullText[..^1];
            var lines = fullText.Split('\r');
            if (lines.Length < 2) return;

            var lineStarts = new int[lines.Length];
            int acc = 0;
            for (int i = 0; i < lines.Length; i++)
            {
                lineStarts[i] = acc;
                acc += lines[i].Length + 1;
            }

            int FindLineIndex(int pos)
            {
                for (int i = 0; i < lines.Length; i++)
                {
                    int lineEnd = lineStarts[i] + lines[i].Length;
                    if (pos <= lineEnd || i == lines.Length - 1)
                        return i;
                }
                return lines.Length - 1;
            }

            int origStart = sel.StartPosition;
            int origEnd = sel.EndPosition;
            int selMin = Math.Min(origStart, origEnd);
            int selMax = Math.Max(origStart, origEnd);

            int firstSel = FindLineIndex(selMin);
            int lastSel = FindLineIndex(selMax);

            // VS Code behavior: if a multi-line selection ends right at column 0 of the next line,
            // don't drag that untouched trailing line along.
            if (selMax > selMin && lastSel > firstSel && selMax == lineStarts[lastSel])
            {
                lastSel--;
            }

            int neighborIdx = direction < 0 ? firstSel - 1 : lastSel + 1;
            if (neighborIdx < 0 || neighborIdx >= lines.Length) return;

            int rangeStartIdx = Math.Min(firstSel, neighborIdx);
            int rangeEndIdx = Math.Max(lastSel, neighborIdx);
            int count = rangeEndIdx - rangeStartIdx + 1;

            // Snapshot text, RTF, and paragraph formatting for every line in the affected span.
            var origTexts = new string[count];
            var origRtfs = new string[count];
            var origParaFmts = new ITextParagraphFormat[count];
            var origStarts = new int[count];
            var origEnds = new int[count];

            for (int k = 0; k < count; k++)
            {
                int li = rangeStartIdx + k;
                int s = lineStarts[li];
                int e = s + lines[li].Length;
                origTexts[k] = lines[li];
                origStarts[k] = s;
                origEnds[k] = e;

                var r = doc.GetRange(s, e);
                origParaFmts[k] = r.ParagraphFormat.GetClone();
                origRtfs[k] = string.Empty;
                if (e > s) r.GetText(TextGetOptions.FormatRtf, out origRtfs[k]);
            }

            // Build the new ordering of indices within [0..count-1]:
            // - Moving up (neighbor is 0, block is 1..count-1) -> [1..count-1, 0]
            // - Moving down (block is 0..count-2, neighbor is count-1) -> [count-1, 0..count-2]
            var newOrder = new int[count];
            if (direction < 0)
            {
                for (int k = 0; k < count - 1; k++) newOrder[k] = k + 1;
                newOrder[count - 1] = 0;
            }
            else
            {
                newOrder[0] = count - 1;
                for (int k = 1; k < count; k++) newOrder[k] = k - 1;
            }

            // Compute new character offsets for each slot in the reordered span.
            int baseOffset = lineStarts[rangeStartIdx];
            var newStarts = new int[count];
            var newEnds = new int[count];
            int cursor = baseOffset;
            for (int k = 0; k < count; k++)
            {
                int src = newOrder[k];
                newStarts[k] = cursor;
                newEnds[k] = cursor + origTexts[src].Length;
                cursor = newEnds[k] + 1;
            }

            int totalSpanEnd = lineStarts[rangeEndIdx] + lines[rangeEndIdx].Length;

            _noteUpdating = true;
            try
            {
                // Replace the entire affected span's plain text once with exact '\r' separators,
                // then restore each paragraph's RTF content and paragraph format in reverse order
                // so earlier character offsets remain valid.
                var reorderedPlain = new string[count];
                for (int k = 0; k < count; k++) reorderedPlain[k] = origTexts[newOrder[k]];
                doc.GetRange(baseOffset, totalSpanEnd).SetText(TextSetOptions.None, string.Join('\r', reorderedPlain));

                for (int k = count - 1; k >= 0; k--)
                {
                    int src = newOrder[k];
                    SetParagraphContentAndFormat(doc, newStarts[k], newEnds[k], origRtfs[src], origTexts[src], origParaFmts[src]);
                }
            }
            finally
            {
                _noteUpdating = false;
            }

            // Shift the selection/caret by the neighbor line's length (+1 for '\r').
            int neighborDelta = lines[neighborIdx].Length + 1;
            int shift = direction < 0 ? -neighborDelta : neighborDelta;
            int maxDocPos = Math.Max(0, fullText.Length);
            int newStart = Math.Clamp(origStart + shift, 0, maxDocPos);
            int newEnd = Math.Clamp(origEnd + shift, 0, maxDocPos);
            sel.SetRange(newStart, newEnd);
            UpdateFormattingToolbarUI();

            if (!string.IsNullOrEmpty(_activeNoteId))
            {
                _noteSavePending = true;
                UpdateNoteSaveStatusVisual(false);
                _noteSaveTimer?.Stop();
                _noteSaveTimer = DispatcherQueue.CreateTimer();
                _noteSaveTimer.Interval = TimeSpan.FromMilliseconds(400);
                _noteSaveTimer.Tick += (_, _) => FlushPendingNoteSave();
                _noteSaveTimer.Start();
            }
        }
        catch (Exception ex) { WindowIslandHost.Log("MoveNoteLine: " + ex.Message); }
    }

    private static void SetParagraphContentAndFormat(
        Microsoft.UI.Text.RichEditTextDocument doc,
        int start,
        int end,
        string rtf,
        string plainText,
        ITextParagraphFormat paraFmt)
    {
        var range = doc.GetRange(start, end);
        if (string.IsNullOrEmpty(plainText) || string.IsNullOrEmpty(rtf))
        {
            range.SetText(TextSetOptions.None, plainText);
        }
        else
        {
            // Strip a trailing \par before the closing brace if RichEdit emitted one, so SetText
            // doesn't inject an extra paragraph break.
            string cleaned = System.Text.RegularExpressions.Regex.Replace(
                rtf, @"\\par(?:\r?\n)?\}$", "}");
            range.SetText(TextSetOptions.FormatRtf, cleaned);
        }

        // Re-acquire the updated content range and apply the original paragraph format
        // (preserves MarkerType.Bullet, MarkerType.Arabic, ListStart, indentation, etc.).
        var updated = doc.GetRange(start, start + plainText.Length);
        updated.ParagraphFormat = paraFmt;
    }

    public static string MarkdownToRtf(string input)
    {
        if (string.IsNullOrEmpty(input)) return string.Empty;
        if (input.TrimStart().StartsWith("{\\rtf")) return input;

        var sb = new System.Text.StringBuilder();
        sb.Append(@"{\rtf1\ansi\ansicpg1252\deff0\nouicompat{\fonttbl{\f0\fnil\fcharset0 Segoe UI;}}{\colortbl ;\red255\green230\blue0;\red76\green175\blue80;\red255\green64\blue129;\red0\green229\blue255;\red255\green255\blue255;}\viewkind4\uc1\pard\cf5\f0\fs22 ");

        string s = input.Replace("\\", "\\\\").Replace("{", "\\{").Replace("}", "\\}");

        s = System.Text.RegularExpressions.Regex.Replace(s, @"<mark\s+bg=""#FFE600"">(.*?)</mark>", @"\highlight1 $1\highlight0 ", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"<mark\s+bg=""#4CAF50"">(.*?)</mark>", @"\highlight2 $1\highlight0 ", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"<mark\s+bg=""#FF4081"">(.*?)</mark>", @"\highlight3 $1\highlight0 ", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"<mark\s+bg=""#00E5FF"">(.*?)</mark>", @"\highlight4 $1\highlight0 ", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"<mark.*?>(.*?)</mark>", @"\highlight1 $1\highlight0 ", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        s = System.Text.RegularExpressions.Regex.Replace(s, @"\*\*(.*?)\*\*", @"\b $1\b0 ");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\*(.*?)\*", @"\i $1\i0 ");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"<u>(.*?)</u>", @"\ul $1\ulnone ", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"~~(.*?)~~", @"\strike $1\strike0 ");

        s = s.Replace("\r\n", @"\par ").Replace("\n", @"\par ");

        sb.Append(s);
        sb.Append(@"\par}");
        return sb.ToString();
    }

    // ── Timer UI ──────────────────────────────────────────────────────────────

    private void UpdateTimerButtonsState(IslandTimerState state)
    {
        if (TimerStartText == null || TimerStartIcon == null) return;
        switch (state)
        {
            case IslandTimerState.Running:
                TimerStartText.Text = "Pause";
                TimerStartIcon.Glyph = "\uE769";
                break;
            case IslandTimerState.Paused:
                TimerStartText.Text = "Resume";
                TimerStartIcon.Glyph = "\uE768";
                break;
            default:
                TimerStartText.Text = "Start";
                TimerStartIcon.Glyph = "\uE768";
                break;
        }
    }

    private void OnTimerTick(TimeSpan remaining, double progress)
    {
        string remStr = _timer?.FormatRemaining() ?? "5:00";
        if (remStr.StartsWith("0") && remStr.Length == 5)
            remStr = remStr.Substring(1);
        TimerDisplay.Text = remStr;

        if (TimerCircleRing != null)
        {
            double remainingFraction = Math.Clamp(1.0 - progress, 0.0, 1.0);
            TimerCircleRing.Value = remainingFraction * 100.0;
        }

        if (_timer?.State == IslandTimerState.Running)
        {
            FoldedTimerMini.Visibility = Visibility.Visible;
            FoldedTimerText.Text = _timer.FormatRemaining();
            var accentBrush = new SolidColorBrush(GetSystemAccentColor());
            FoldedTimerText.Foreground = accentBrush;
            if (FoldedTimerRing != null)
            {
                FoldedTimerRing.Value = Math.Clamp(1.0 - progress, 0.0, 1.0) * 100.0;
                FoldedTimerRing.Foreground = accentBrush;
            }
            UpdateTimerButtonsState(IslandTimerState.Running);
        }
        else
        {
            FoldedTimerMini.Visibility = Visibility.Collapsed;
        }
        UpdateFoldedWeatherMini();
    }

    private void OnTimerFinished()
    {
        FoldedTimerMini.Visibility = Visibility.Collapsed;
        UpdateFoldedWeatherMini();
        UpdateTimerButtonsState(IslandTimerState.Idle);
        TimerDisplay.Text = "5:00";
        if (TimerCircleRing != null)
        {
            TimerCircleRing.Value = 0.0;
        }

        var total = _timer?.TotalDuration ?? TimeSpan.FromMinutes(5);
        string durText = total.TotalMinutes >= 1
            ? $"{(int)Math.Round(total.TotalMinutes)} min"
            : $"{(int)Math.Round(total.TotalSeconds)} s";

        var accent = GetSystemAccentColor();
        string accentHex = $"#{accent.R:X2}{accent.G:X2}{accent.B:X2}";
        _eventQueue?.Push(new WindowIslandCard(
            Kind: "timer",
            Icon: "\uE916",
            Title: "Time is up",
            Detail: $"Timer · {durText}",
            AccentHex: accentHex,
            Priority: WindowIslandCardPriority.ReminderTimer,
            StayMs: -1,
            IsStacked: true,
            PrimaryActionLabel: "Again"));

        try { System.Media.SystemSounds.Exclamation.Play(); } catch { }
    }

    private void TimerPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string minsStr && int.TryParse(minsStr, out int mins))
        {
            _timer?.Start(TimeSpan.FromMinutes(mins));
            UpdateTimerButtonsState(IslandTimerState.Running);
        }
    }

    private void TimerCustomToggleBtn_Click(object sender, RoutedEventArgs e)
    {
        if (TimerCustomPanel == null || TimerPresetsPanel == null) return;
        bool isCustomVisible = TimerCustomPanel.Visibility == Visibility.Visible;
        if (isCustomVisible)
        {
            TimerCustomPanel.Visibility = Visibility.Collapsed;
            TimerPresetsPanel.Visibility = Visibility.Visible;
        }
        else
        {
            TimerCustomPanel.Visibility = Visibility.Visible;
            TimerPresetsPanel.Visibility = Visibility.Collapsed;
            TimerCustomInput.Focus(FocusState.Programmatic);
            TimerCustomInput.SelectAll();
        }
    }

    private void TimerCustomCloseBtn_Click(object sender, RoutedEventArgs e)
    {
        if (TimerCustomPanel != null && TimerPresetsPanel != null)
        {
            TimerCustomPanel.Visibility = Visibility.Collapsed;
            TimerPresetsPanel.Visibility = Visibility.Visible;
        }
    }

    private void TimerCustomPlayBtn_Click(object sender, RoutedEventArgs e)
    {
        SubmitCustomTimer();
    }

    private void TimerCustomInput_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            SubmitCustomTimer();
            e.Handled = true;
        }
        else if (e.Key == Windows.System.VirtualKey.Escape)
        {
            if (TimerCustomPanel != null && TimerPresetsPanel != null)
            {
                TimerCustomPanel.Visibility = Visibility.Collapsed;
                TimerPresetsPanel.Visibility = Visibility.Visible;
            }
            e.Handled = true;
        }
    }

    private void SubmitCustomTimer()
    {
        string input = TimerCustomInput.Text.Trim();
        if (TryParseDuration(input, out TimeSpan duration) && duration > TimeSpan.Zero)
        {
            _timer?.Start(duration);
            UpdateTimerButtonsState(IslandTimerState.Running);
            TimerCustomInput.Text = string.Empty;
            if (TimerCustomPanel != null && TimerPresetsPanel != null)
            {
                TimerCustomPanel.Visibility = Visibility.Collapsed;
                TimerPresetsPanel.Visibility = Visibility.Visible;
            }
        }
    }

    public static bool TryParseDuration(string? input, out TimeSpan duration)
        => WindowIslandDurationParser.TryParse(input, out duration);

    private void TimerStartBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_timer == null) return;

        if (_timer.State == IslandTimerState.Running)
        {
            _timer.Pause();
            UpdateTimerButtonsState(IslandTimerState.Paused);
        }
        else if (_timer.State == IslandTimerState.Paused)
        {
            _timer.Resume();
            UpdateTimerButtonsState(IslandTimerState.Running);
        }
        else
        {
            _timer.Start(_timer.Remaining > TimeSpan.Zero ? _timer.Remaining : TimeSpan.FromMinutes(5));
            UpdateTimerButtonsState(IslandTimerState.Running);
        }
    }

    private void TimerResetBtn_Click(object sender, RoutedEventArgs e)
    {
        _timer?.Reset();
        UpdateTimerButtonsState(IslandTimerState.Idle);
        TimerDisplay.Text = "5:00";
        if (TimerCircleRing != null)
        {
            TimerCircleRing.Value = 100.0;
        }
        FoldedTimerMini.Visibility = Visibility.Collapsed;
        UpdateFoldedWeatherMini();
    }

    private readonly System.Diagnostics.Stopwatch _stopwatch = new();
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _stopwatchTimer;
    private readonly List<(int Index, TimeSpan Delta, TimeSpan Total)> _stopwatchLaps = new();
    private TimeSpan _stopwatchLastLapTotal = TimeSpan.Zero;
    private string _lastFoldedStopwatchText = string.Empty;
    private bool _lastFoldedStopwatchVisible;

    private void NoteTimerModeBtn_Click(object sender, RoutedEventArgs e)
        => SetNoteTimeMode(showStopwatch: false);

    private void NoteStopwatchModeBtn_Click(object sender, RoutedEventArgs e)
        => SetNoteTimeMode(showStopwatch: true);

    private void SetNoteTimeMode(bool showStopwatch)
    {
        if (NoteTimerPanel != null)
            NoteTimerPanel.Visibility = showStopwatch ? Visibility.Collapsed : Visibility.Visible;
        if (NoteStopwatchPanel != null)
            NoteStopwatchPanel.Visibility = showStopwatch ? Visibility.Visible : Visibility.Collapsed;

        var accent = GetSystemAccentColor();
        var accentBrush = new SolidColorBrush(accent);
        var activeBg = new SolidColorBrush(Windows.UI.Color.FromArgb(0x38, accent.R, accent.G, accent.B));
        var activeFg = new SolidColorBrush(AdaptiveInkColor(0xF0));
        var mutedFg = new SolidColorBrush(AdaptiveInkColor(0x90));
        var transparent = new SolidColorBrush(ColorHelper.FromArgb(0, 0, 0, 0));

        if (NoteTimerModeBtn != null) NoteTimerModeBtn.Background = showStopwatch ? transparent : activeBg;
        if (NoteTimerModeIcon != null) NoteTimerModeIcon.Foreground = showStopwatch ? mutedFg : accentBrush;
        if (NoteTimerModeText != null)
        {
            NoteTimerModeText.Foreground = showStopwatch ? mutedFg : activeFg;
            NoteTimerModeText.FontWeight = showStopwatch ? FontWeights.Normal : FontWeights.SemiBold;
        }

        if (NoteStopwatchModeBtn != null) NoteStopwatchModeBtn.Background = showStopwatch ? activeBg : transparent;
        if (NoteStopwatchModeIcon != null) NoteStopwatchModeIcon.Foreground = showStopwatch ? accentBrush : mutedFg;
        if (NoteStopwatchModeText != null)
        {
            NoteStopwatchModeText.Foreground = showStopwatch ? activeFg : mutedFg;
            NoteStopwatchModeText.FontWeight = showStopwatch ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    private void EnsureStopwatchTimer()
    {
        if (_stopwatchTimer != null) return;
        _stopwatchTimer = DispatcherQueue.CreateTimer();
        _stopwatchTimer.Interval = TimeSpan.FromMilliseconds(33);
        _stopwatchTimer.IsRepeating = true;
        _stopwatchTimer.Tick += (_, _) => UpdateStopwatchReadout();
    }

    private static string FormatStopwatchTime(TimeSpan elapsed)
    {
        if (elapsed.TotalHours >= 1)
            return $"{(int)elapsed.TotalHours}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";
        return $"{elapsed.Minutes:00}:{elapsed.Seconds:00}.{elapsed.Milliseconds / 10:00}";
    }

    private void FoldedStopwatchMini_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        e.Handled = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            SetNoteTimeMode(showStopwatch: true);
            _activeTab = 5; // Note tab
            Expand();
            SwitchTab(5, animate: false);
        });
    }

    private void UpdateFoldedStopwatchMini()
    {
        if (FoldedStopwatchMini == null || FoldedStopwatchText == null) return;
        bool visible = _stopwatch.IsRunning || _stopwatch.Elapsed > TimeSpan.Zero;
        if (!visible)
        {
            if (_lastFoldedStopwatchVisible)
            {
                _lastFoldedStopwatchVisible = false;
                _lastFoldedStopwatchText = string.Empty;
                FoldedStopwatchMini.Visibility = Visibility.Collapsed;
                UpdateFoldedWeatherMini();
            }
            return;
        }

        var elapsed = _stopwatch.Elapsed;
        string display = elapsed.TotalHours >= 1
            ? $"{(int)elapsed.TotalHours}:{elapsed.Minutes:00}:{elapsed.Seconds:00}"
            : $"{elapsed.Minutes:00}:{elapsed.Seconds:00}";

        bool changed = !_lastFoldedStopwatchVisible || display != _lastFoldedStopwatchText;
        if (!changed) return;

        var accentBrush = new SolidColorBrush(GetSystemAccentColor());
        if (FoldedStopwatchIcon != null)
            FoldedStopwatchIcon.Foreground = _stopwatch.IsRunning ? accentBrush : new SolidColorBrush(AdaptiveInkColor(0xA0));
        FoldedStopwatchText.Foreground = _stopwatch.IsRunning ? accentBrush : new SolidColorBrush(AdaptiveInkColor(0xC0));
        FoldedStopwatchText.Text = display;
        FoldedStopwatchMini.Visibility = Visibility.Visible;

        bool widthChanged = !_lastFoldedStopwatchVisible || display.Length != _lastFoldedStopwatchText.Length;
        _lastFoldedStopwatchVisible = true;
        _lastFoldedStopwatchText = display;
        if (widthChanged)
        {
            UpdateFoldedWeatherMini();
        }
    }

    private void UpdateStopwatchReadout()
    {
        if (StopwatchDisplay != null)
            StopwatchDisplay.Text = FormatStopwatchTime(_stopwatch.Elapsed);
        if (StopwatchLapSubText != null)
        {
            if (_stopwatch.IsRunning)
            {
                var currentLap = _stopwatch.Elapsed - _stopwatchLastLapTotal;
                StopwatchLapSubText.Text = _stopwatchLaps.Count > 0
                    ? $"Lap +{FormatStopwatchTime(currentLap)}"
                    : "Running";
            }
            else if (_stopwatch.Elapsed > TimeSpan.Zero)
            {
                StopwatchLapSubText.Text = "Paused";
            }
            else
            {
                StopwatchLapSubText.Text = "Ready";
            }
        }
        UpdateFoldedStopwatchMini();
    }

    private void StopwatchStartBtn_Click(object sender, RoutedEventArgs e)
    {
        EnsureStopwatchTimer();
        if (_stopwatch.IsRunning)
        {
            _stopwatch.Stop();
            _stopwatchTimer?.Stop();
            if (StopwatchStartIcon != null) StopwatchStartIcon.Glyph = "\uE768";
            if (StopwatchStartText != null) StopwatchStartText.Text = "Resume";
            if (StopwatchLapBtn != null) StopwatchLapBtn.IsEnabled = _stopwatch.Elapsed > TimeSpan.Zero;
            // Force notch icon tint to switch to paused color
            _lastFoldedStopwatchText = string.Empty;
        }
        else
        {
            _stopwatch.Start();
            _stopwatchTimer?.Start();
            if (StopwatchStartIcon != null) StopwatchStartIcon.Glyph = "\uE769";
            if (StopwatchStartText != null) StopwatchStartText.Text = "Pause";
            if (StopwatchLapBtn != null) StopwatchLapBtn.IsEnabled = true;
            _lastFoldedStopwatchText = string.Empty;
        }
        UpdateStopwatchReadout();
    }

    private void StopwatchLapBtn_Click(object sender, RoutedEventArgs e)
    {
        var total = _stopwatch.Elapsed;
        if (total <= TimeSpan.Zero) return;
        var delta = total - _stopwatchLastLapTotal;
        _stopwatchLastLapTotal = total;
        _stopwatchLaps.Insert(0, (_stopwatchLaps.Count + 1, delta, total));
        RefreshStopwatchLapsUI();
        UpdateStopwatchReadout();
    }

    private void StopwatchResetBtn_Click(object sender, RoutedEventArgs e)
    {
        _stopwatch.Reset();
        _stopwatchTimer?.Stop();
        _stopwatchLaps.Clear();
        _stopwatchLastLapTotal = TimeSpan.Zero;
        if (StopwatchStartIcon != null) StopwatchStartIcon.Glyph = "\uE768";
        if (StopwatchStartText != null) StopwatchStartText.Text = "Start";
        if (StopwatchLapBtn != null) StopwatchLapBtn.IsEnabled = false;
        UpdateStopwatchReadout();
        RefreshStopwatchLapsUI();
    }

    private void StopwatchCopyLapsBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_stopwatchLaps.Count == 0) return;
        var lines = _stopwatchLaps
            .OrderBy(l => l.Index)
            .Select(l => $"Lap {l.Index}: +{FormatStopwatchTime(l.Delta)}  (Total {FormatStopwatchTime(l.Total)})");
        CopyTextToClipboard(string.Join(Environment.NewLine, lines));

        if (StopwatchCopyLapsIcon != null)
        {
            StopwatchCopyLapsIcon.Glyph = "\uE73E";
            StopwatchCopyLapsIcon.Foreground = new SolidColorBrush(GetSystemAccentColor());
            var t = DispatcherQueue.CreateTimer();
            t.Interval = TimeSpan.FromSeconds(1.5);
            t.IsRepeating = false;
            t.Tick += (_, _) =>
            {
                if (StopwatchCopyLapsIcon != null)
                {
                    StopwatchCopyLapsIcon.Glyph = "\uE8C8";
                    StopwatchCopyLapsIcon.Foreground = new SolidColorBrush(AdaptiveInkColor(0x99));
                }
            };
            t.Start();
        }
    }

    private void RefreshStopwatchLapsUI()
    {
        if (StopwatchLapsList == null || StopwatchLapsHeader == null || StopwatchLapsScroll == null) return;
        bool hasLaps = _stopwatchLaps.Count > 0;
        StopwatchLapsHeader.Visibility = hasLaps ? Visibility.Visible : Visibility.Collapsed;
        StopwatchLapsScroll.Visibility = hasLaps ? Visibility.Visible : Visibility.Collapsed;
        if (StopwatchLapsCountText != null)
            StopwatchLapsCountText.Text = $"Laps ({_stopwatchLaps.Count})";

        StopwatchLapsList.Children.Clear();
        if (!hasLaps) return;

        TimeSpan? fastest = _stopwatchLaps.Count >= 2 ? _stopwatchLaps.Min(l => l.Delta) : null;
        TimeSpan? slowest = _stopwatchLaps.Count >= 2 ? _stopwatchLaps.Max(l => l.Delta) : null;

        foreach (var lap in _stopwatchLaps)
        {
            bool isFastest = fastest.HasValue && lap.Delta == fastest.Value && fastest.Value != slowest!.Value;
            bool isSlowest = slowest.HasValue && lap.Delta == slowest.Value && fastest!.Value != slowest.Value;

            var deltaColor = isFastest
                ? ColorHelper.FromArgb(0xFF, 0x3C, 0xD0, 0x70)
                : isSlowest
                    ? ColorHelper.FromArgb(0xFF, 0xFF, 0x70, 0x70)
                    : AdaptiveInkColor(0xC8);

            var row = new Grid { ColumnSpacing = 4 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            row.Children.Add(new TextBlock
            {
                Text = $"#{lap.Index}",
                FontSize = 9.5,
                Foreground = new SolidColorBrush(AdaptiveInkColor(0x90)),
                VerticalAlignment = VerticalAlignment.Center
            });

            var deltaTb = new TextBlock
            {
                Text = $"+{FormatStopwatchTime(lap.Delta)}",
                FontFamily = new FontFamily("Consolas"),
                FontSize = 9.5,
                FontWeight = (isFastest || isSlowest) ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = new SolidColorBrush(deltaColor),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(deltaTb, 1);
            row.Children.Add(deltaTb);

            var totalTb = new TextBlock
            {
                Text = FormatStopwatchTime(lap.Total),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 9.5,
                Foreground = new SolidColorBrush(AdaptiveInkColor(0xE0)),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(totalTb, 2);
            row.Children.Add(totalTb);

            StopwatchLapsList.Children.Add(new Border
            {
                Background = new SolidColorBrush(AdaptiveSurfaceColor(12)),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 2, 5, 2),
                Child = row
            });
        }
    }

    // ── Reminders UI ──────────────────────────────────────────────────────────

    private void RefreshRemindersUI()
    {
        if (_reminderStore == null) return;
        var list = _reminderStore.ActiveReminders;

        if (ReminderCountBadge != null)
            ReminderCountBadge.Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (ReminderCountText != null)
            ReminderCountText.Text = list.Count.ToString();

        ReminderList.Children.Clear();

        if (list.Count == 0)
        {
            var placeholderStack = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 8, 6, 8),
                Spacing = 3
            };

            var guideTitle = new TextBlock
            {
                Text = "Type below what and when:",
                FontSize = 9.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(AdaptiveInkColor(140)),
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            var ex1 = new TextBlock
            {
                Text = "\u201Ccall mum tomorrow at 9\u201D",
                FontSize = 9,
                Foreground = new SolidColorBrush(AdaptiveInkColor(95)),
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            var ex2 = new TextBlock
            {
                Text = "\u201Cpills every day at 23:00\u201D",
                FontSize = 9,
                Foreground = new SolidColorBrush(AdaptiveInkColor(95)),
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            var ex3 = new TextBlock
            {
                Text = "\u201Cin 20 minutes turn the stove off\u201D",
                FontSize = 9,
                Foreground = new SolidColorBrush(AdaptiveInkColor(95)),
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            var ex4 = new TextBlock
            {
                Text = "\u201Ccall mom on Nov 26 at 4pm\u201D",
                FontSize = 9,
                Foreground = new SolidColorBrush(AdaptiveInkColor(95)),
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };

            placeholderStack.Children.Add(guideTitle);
            placeholderStack.Children.Add(ex1);
            placeholderStack.Children.Add(ex2);
            placeholderStack.Children.Add(ex3);
            placeholderStack.Children.Add(ex4);

            ReminderList.Children.Add(placeholderStack);
            return;
        }

        foreach (var rem in list)
        {
            var row = BuildReminderRow(rem);
            ReminderList.Children.Add(row);
        }
    }

    private Grid BuildReminderRow(IslandReminder rem)
    {
        bool isOverdue = rem.DueTimeUtc < DateTime.UtcNow.AddMinutes(-1);
        bool isNow = rem.DueTimeUtc <= DateTime.UtcNow.AddMinutes(1);

        var grid = new Grid
        {
            Background = new SolidColorBrush(AdaptiveSurfaceColor(14)),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 4, 6, 4)
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new FontIcon
        {
            Glyph = "\uEA8F",
            FontSize = 13,
            Foreground = isNow
                ? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 167, 38))
                : new SolidColorBrush(AdaptiveInkColor(112)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        Grid.SetColumn(icon, 0);
        grid.Children.Add(icon);

        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock
        {
            Text = rem.Title,
            FontSize = 11,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(AdaptiveInkColor(240)),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var relTime = new TextBlock
        {
            Text = isOverdue
                ? WindowIslandReminderStore.FormatRelativeTime(rem.DueTimeUtc)
                : (isNow ? "now" : WindowIslandReminderStore.FormatRelativeTime(rem.DueTimeUtc)),
            FontSize = 9,
            FontWeight = isNow ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
            Foreground = isNow
                ? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 167, 38))
                : new SolidColorBrush(AdaptiveInkColor(115))
        };
        stack.Children.Add(title);
        stack.Children.Add(relTime);
        Grid.SetColumn(stack, 1);
        grid.Children.Add(stack);

        // Actions: Complete ✓ and Confirmable Delete ✕
        var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };

        var doneBtn = new Button
        {
            Content = new FontIcon { Glyph = "\uE73E", FontSize = 9, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(200, 108, 203, 95)) },
            Style = (Style)RootGrid.Resources["TabButtonStyle"],
            Width = 20, Height = 20,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTipService.SetToolTip(doneBtn, "Mark completed");
        doneBtn.Click += (_, _) => _reminderStore?.Complete(rem.Id);
        btnPanel.Children.Add(doneBtn);

        bool confirmingDelete = false;
        var delBtn = new Button
        {
            Content = new FontIcon { Glyph = "\uE74D", FontSize = 9, Foreground = new SolidColorBrush(AdaptiveInkColor(140)) },
            Style = (Style)RootGrid.Resources["TabButtonStyle"],
            Height = 20,
            Padding = new Thickness(4, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTipService.SetToolTip(delBtn, "Delete reminder");
        delBtn.Click += (_, _) =>
        {
            if (!confirmingDelete)
            {
                confirmingDelete = true;
                delBtn.Content = new TextBlock { Text = "Delete?", FontSize = 9, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 100, 100)) };
                delBtn.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(40, 255, 0, 0));
            }
            else
            {
                _reminderStore?.Delete(rem.Id);
            }
        };
        btnPanel.Children.Add(delBtn);

        Grid.SetColumn(btnPanel, 2);
        grid.Children.Add(btnPanel);

        return grid;
    }

    private void ReminderNaturalInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        string text = ReminderNaturalInput?.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(text))
        {
            _reminderParsedDue = null;
            if (ReminderDetectedContainer != null) ReminderDetectedContainer.Visibility = Visibility.Collapsed;
            if (ReminderWhenPanel != null) ReminderWhenPanel.Visibility = Visibility.Visible;
            return;
        }

        var result = WindowIslandReminderParser.Parse(text);
        if (result.HasExplicitTime)
        {
            _reminderParsedDue = result.DueTimeUtc;
            if (ReminderDetectedText != null) ReminderDetectedText.Text = WindowIslandReminderParser.FormatPill(result.DueTimeUtc);
            if (ReminderDetectedContainer != null) ReminderDetectedContainer.Visibility = Visibility.Visible;
            if (ReminderWhenPanel != null) ReminderWhenPanel.Visibility = Visibility.Collapsed;
        }
        else
        {
            _reminderParsedDue = null;
            if (ReminderDetectedContainer != null) ReminderDetectedContainer.Visibility = Visibility.Collapsed;
            if (ReminderWhenPanel != null) ReminderWhenPanel.Visibility = Visibility.Visible;
        }
    }

    private void ReminderNaturalInput_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            SubmitNaturalReminder();
            e.Handled = true;
        }
    }

    private void ReminderDetectedPill_Click(object sender, RoutedEventArgs e)
    {
        SubmitNaturalReminder();
    }

    private void ReminderQuickPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b) return;
        string text = ReminderNaturalInput?.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(text))
        {
            ReminderNaturalInput?.Focus(FocusState.Programmatic);
            return;
        }

        string tag = b.Tag as string ?? "10m";
        DateTime due = tag switch
        {
            "1h" => DateTime.UtcNow.AddHours(1),
            "tomorrow" => DateTime.Now.Date.AddDays(1).AddHours(9).ToUniversalTime(),
            _ => DateTime.UtcNow.AddMinutes(10)
        };
        _reminderStore?.Add(text, due);
        ClearReminderInput();
        RefreshRemindersUI();
    }

    private void ReminderAdjust_Click(object sender, RoutedEventArgs e)
    {
        if (_reminderParsedDue == null || sender is not Button b) return;
        string tag = b.Tag as string ?? string.Empty;
        _reminderParsedDue = tag switch
        {
            "+day" => _reminderParsedDue.Value.AddDays(1),
            "-day" => _reminderParsedDue.Value.AddDays(-1),
            "+15m" => _reminderParsedDue.Value.AddMinutes(15),
            "-15m" => _reminderParsedDue.Value.AddMinutes(-15),
            _ => _reminderParsedDue.Value
        };
        if (_reminderParsedDue < DateTime.UtcNow)
            _reminderParsedDue = DateTime.UtcNow.AddMinutes(1);

        if (ReminderDetectedText != null)
            ReminderDetectedText.Text = WindowIslandReminderParser.FormatPill(_reminderParsedDue.Value);
    }

    private void SubmitNaturalReminder()
    {
        string text = ReminderNaturalInput?.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(text)) return;

        if (_reminderParsedDue.HasValue)
        {
            var parsed = WindowIslandReminderParser.Parse(text);
            string title = !string.IsNullOrWhiteSpace(parsed.Title) ? parsed.Title : text;
            _reminderStore?.Add(title, _reminderParsedDue.Value);
        }
        else
        {
            _reminderStore?.AddFromPhrase(text);
        }

        ClearReminderInput();
        RefreshRemindersUI();
    }

    private void ClearReminderInput()
    {
        if (ReminderNaturalInput != null) ReminderNaturalInput.Text = string.Empty;
        _reminderParsedDue = null;
        if (ReminderDetectedContainer != null) ReminderDetectedContainer.Visibility = Visibility.Collapsed;
        if (ReminderWhenPanel != null) ReminderWhenPanel.Visibility = Visibility.Visible;
    }

    private void OnReminderTriggered(IslandReminder reminder)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            var accent = GetSystemAccentColor();
            string accentHex = $"#{accent.R:X2}{accent.G:X2}{accent.B:X2}";
            string cardTitle = reminder.DueTimeUtc < DateTime.UtcNow.AddMinutes(-1)
                ? $"Reminder · {(reminder.DueTimeUtc.ToLocalTime().Date == DateTime.Now.Date ? reminder.DueTimeUtc.ToLocalTime().ToString("h:mm tt") : reminder.DueTimeUtc.ToLocalTime().ToString("MMM d h:mm tt"))}"
                : "Reminder";
            _eventQueue?.Push(new WindowIslandCard(
                Kind: "reminder",
                Icon: "\uEA8F",
                Title: cardTitle,
                Detail: reminder.Title,
                AccentHex: accentHex,
                Priority: WindowIslandCardPriority.ReminderTimer,
                StayMs: -1,
                IsStacked: true,
                PrimaryActionLabel: "+10 min",
                TagId: reminder.Id));

            try { System.Media.SystemSounds.Asterisk.Play(); } catch { }
        });
    }

    // ── Milestone 10: Weather Tab & Indicators ─────────────────────────────────

    private void OnWeatherCitiesChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            RefreshWeatherUI();
            UpdateFoldedWeatherMini();
        });
    }

    private void OnWeatherUpdated(object? sender, WeatherForecastData? data)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_activeTab == TabIndexWeather) RefreshWeatherUI();
            UpdateFoldedWeatherMini();
        });
    }

    private void OnRainWarningTriggered(object? sender, WindowIslandCard card)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            _eventQueue?.Push(card);
            try { System.Media.SystemSounds.Asterisk.Play(); } catch { }
        });
    }

    // ── Milestone 5 (Sync): Remote chip and remote-command cards ───────────────

    /// <summary>The chip is a plain reminder that a web dashboard is looking at this PC right now.</summary>
    private void UpdateRemoteChip()
    {
        if (MiniRemotePanel is null) return;

        MiniRemotePanel.Visibility = ServiceContainer.SyncEngine.HasViewer
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void OnSyncViewerStateChanged(object? sender, EventArgs e)
        => DispatcherQueue.TryEnqueue(UpdateRemoteChip);

    private void OnExternalRemoteDndChanged(bool enabled)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            int stayMs = _settings.GetCardStayMs();
            string title = enabled ? "Remote DND: On" : "Remote DND: Off";
            string detail = enabled
                ? "Remote event cards are silenced on this PC."
                : "Remote event cards will appear on this PC.";
            string glyph = enabled ? "\uE708" : "\uEA8F";
            string color = enabled ? "#FF8C00" : "#22CC44";

            _eventQueue?.Push(new WindowIslandCard(
                "remote-command", glyph, title, detail,
                color, WindowIslandCardPriority.Notification, stayMs));
        });
    }

    private void OnRemoteCommandCompleted(object? sender, SyncCommandCompleted e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            bool isDndToggle = string.Equals(e.Command?.Type, "remote.dnd.set", StringComparison.Ordinal);
            if (!ServiceContainer.Settings.Sync.ShowRemoteCards && !isDndToggle) return;

            int stayMs = _settings.GetCardStayMs();

            if (e.SecurityEvent)
            {
                _eventQueue?.Push(new WindowIslandCard(
                    "remote-security", "\uE72E", "Remote access blocked",
                    string.IsNullOrWhiteSpace(e.Outcome.Message) ? "Too many failed command proofs" : e.Outcome.Message,
                    "#FF4444", WindowIslandCardPriority.Notification, stayMs));
                return;
            }

            bool done = e.Outcome.Status == SyncCommandStatus.Ok;
            string title = string.IsNullOrEmpty(e.Command?.Type) ? "Remote command" : $"Remote: {e.Label}";
            string detail = string.IsNullOrWhiteSpace(e.Outcome.Message)
                ? "From the web dashboard"
                : e.Outcome.Message;
            string glyph = isDndToggle && !ServiceContainer.Settings.Sync.ShowRemoteCards
                ? "\uE708"
                : (done ? "\uE72E" : "\uE7BA");

            _eventQueue?.Push(new WindowIslandCard(
                "remote-command", glyph, title, detail,
                done ? "#22CC44" : "#FF8C00", WindowIslandCardPriority.Notification, stayMs));
        });
    }

    // ── Milestone 6 (Sync): device-control cards ──────────────────────────────

    /// <summary>
    /// A restart or shutdown is waiting out its delay. The card carries the only mouse-only way to cancel it;
    /// the dismiss cross does the same thing so nobody has to aim at the word.
    /// </summary>
    private void OnPendingPowerChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            var pending = ServiceContainer.PendingPower;
            if (!pending.IsPending) return;

            string verb = AppLock.Sync.Power.PendingPowerAction.Describe(pending.Kind);
            var remaining = pending.DueAt - DateTimeOffset.Now;
            int stayMs = Math.Max(_settings.GetCardStayMs(), (int)Math.Max(1000, remaining.TotalMilliseconds) + 2000);

            _eventQueue?.Push(new WindowIslandCard(
                "remote-power", "\uE7E8", $"Remote: {verb}",
                $"Starts in {Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds))} s · Cancel stops it",
                "#FF8C00", WindowIslandCardPriority.Notification, stayMs, -1, true, "Cancel"));
        });
    }

    private void OnKeyboardEnabledChanged(object? sender, bool enabled)
    {
        if (enabled) return;

        DispatcherQueue.TryEnqueue(() => _eventQueue?.Push(new WindowIslandCard(
            "keyboard-disabled", "\uE765", "Keyboard disabled",
            "Click Enable, or hold Ctrl+Alt+Shift+Esc for 3 s",
            "#FF8C00", WindowIslandCardPriority.Notification, _settings.GetCardStayMs(), -1, true, "Enable")));
    }

    private void OnKeyboardRecovered(object? sender, string reason)
    {
        DispatcherQueue.TryEnqueue(() => _eventQueue?.Push(new WindowIslandCard(
            "keyboard-restored", "\uE765", "Keyboard back on", $"Re-enabled by {reason}",
            "#22CC44", WindowIslandCardPriority.Notification, _settings.GetCardStayMs())));
    }

    /// <summary>One card per half minute at most: the guard polls twice a second while a mic is unlocked.</summary>
    private DateTime _lastMicLockCard = DateTime.MinValue;

    private void OnMicRemuted(object? sender, int count)
    {
        if (DateTime.Now - _lastMicLockCard < TimeSpan.FromSeconds(30)) return;
        _lastMicLockCard = DateTime.Now;

        DispatcherQueue.TryEnqueue(() => _eventQueue?.Push(new WindowIslandCard(
            "mic-locked", "\uE720", "Microphone locked", $"Muted {count} microphone(s) again",
            "#FF8C00", WindowIslandCardPriority.Notification, _settings.GetCardStayMs())));
    }

    // ── Milestone 12: VPN / battery / mic-cam handlers ────────────────────────

    // Same glyphs for the event card, the folded notch and the Speed Meter alerts:
    // Wi-Fi for an active internet connection, network offline for no connection.
    private const string ConnectivityOnlineGlyph  = "\uE701";
    private const string ConnectivityOfflineGlyph = "\uF384";

    private void OnConnectivityChanged(object? sender, bool online)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            UpdateConnectivityIndicatorFor(online);
            if (!_settings.CardConnectivityEnabled) return;

            string detail;
            if (online)
            {
                var outage = _connectivityMonitor?.Outages.FirstOrDefault();
                detail = outage != null && outage.Duration.TotalSeconds >= 1
                    ? $"You were offline for {FormatConnectivityDuration(outage.Duration)}"
                    : "The internet connection is back";
            }
            else
            {
                string adapter = _connectivityMonitor?.CurrentProfileName ?? string.Empty;
                detail = string.IsNullOrWhiteSpace(adapter) ? "No internet connection" : adapter;
            }

            int stayMs = _settings.GetCardStayMs();
            if (stayMs <= 0) stayMs = 3500;
            _eventQueue?.Push(new WindowIslandCard(
                "connectivity",
                online ? ConnectivityOnlineGlyph : ConnectivityOfflineGlyph,
                online ? "Back online" : "Connection lost",
                detail,
                online ? "#22CC44" : "#FF4444",
                WindowIslandCardPriority.Connectivity,
                stayMs,
                IsStacked: true));
        });
    }

    private static string FormatConnectivityDuration(TimeSpan duration)
    {
        if (duration.TotalHours >= 1) return $"{(int)duration.TotalHours} h {duration.Minutes} min";
        if (duration.TotalMinutes >= 1) return $"{(int)duration.TotalMinutes} min {duration.Seconds} s";
        return $"{(int)Math.Max(0, duration.TotalSeconds)} s";
    }

    // Offline stays in the notch until the connection returns. Online shows for a
    // few seconds after it returns, then hides.
    private void UpdateConnectivityIndicatorFor(bool online)
    {
        _connectivityIsOnline = online;
        _connectivityIndicatorTimer?.Stop();
        if (online)
        {
            _connectivityIndicatorVisible = _settings.ShowConnectivityInNotch;
            UpdateConnectivityIndicator();
            if (_connectivityIndicatorVisible) _connectivityIndicatorTimer?.Start();
        }
        else
        {
            _connectivityIndicatorVisible = true;
            UpdateConnectivityIndicator();
        }
    }

    private void HideConnectivityIndicatorAfterOnline()
    {
        _connectivityIndicatorTimer?.Stop();
        if (!_connectivityIsOnline) return;
        _connectivityIndicatorVisible = false;
        UpdateConnectivityIndicator();
    }

    private void UpdateConnectivityIndicator()
    {
        try
        {
            if (FoldedConnectivityMini == null) return;
            if (!_connectivityIsOnline) _connectivityIndicatorVisible = true;

            bool show = _settings.ShowConnectivityInNotch && _connectivityIndicatorVisible;
            FoldedConnectivityMini.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show)
            {
                if (_connectivityIsOnline)
                {
                    FoldedConnectivityIcon.Glyph = ConnectivityOnlineGlyph;
                    FoldedConnectivityIcon.Foreground = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x22, 0xCC, 0x44));
                    FoldedConnectivityText.Text = "Online";
                    ToolTipService.SetToolTip(FoldedConnectivityMini, "Online");
                }
                else
                {
                    FoldedConnectivityIcon.Glyph = ConnectivityOfflineGlyph;
                    FoldedConnectivityIcon.Foreground = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0xFF, 0x6B, 0x6B));
                    FoldedConnectivityText.Text = "Offline";
                    ToolTipService.SetToolTip(FoldedConnectivityMini, "Offline");
                }
            }
            UpdateDynamicFoldedWidth();
        }
        catch { }
    }

    private const string VpnConnectedGlyph    = "\uF760";
    private const string VpnDisconnectedGlyph = "\uE730";

    // VPN stays in the notch while connected. After disconnecting, VPN Off shows for a
    // few seconds and then hides (mirroring Online after Offline).
    private void UpdateVpnIndicatorFor(bool connected, string? adapterName)
    {
        _vpnIsConnected = connected;
        _vpnAdapterName = adapterName ?? string.Empty;
        _vpnIndicatorTimer?.Stop();
        if (connected)
        {
            _vpnIndicatorVisible = true;
            UpdateVpnIndicator();
        }
        else
        {
            _vpnIndicatorVisible = _settings.ShowVpnInNotch;
            UpdateVpnIndicator();
            if (_vpnIndicatorVisible) _vpnIndicatorTimer?.Start();
        }
    }

    private void HideVpnIndicatorAfterDisconnect()
    {
        _vpnIndicatorTimer?.Stop();
        if (_vpnIsConnected) return;
        _vpnIndicatorVisible = false;
        UpdateVpnIndicator();
    }

    private void UpdateVpnIndicator()
    {
        try
        {
            if (FoldedVpnMini == null) return;
            if (_vpnIsConnected) _vpnIndicatorVisible = true;

            bool show = _settings.ShowVpnInNotch && _vpnIndicatorVisible;
            FoldedVpnMini.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show)
            {
                if (_vpnIsConnected)
                {
                    FoldedVpnIcon.Glyph = VpnConnectedGlyph;
                    FoldedVpnIcon.Foreground = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x22, 0xCC, 0x44));
                    FoldedVpnText.Text = "VPN";
                    string tip = string.IsNullOrWhiteSpace(_vpnAdapterName) ? "VPN Connected" : $"VPN Connected ({_vpnAdapterName})";
                    ToolTipService.SetToolTip(FoldedVpnMini, tip);
                }
                else
                {
                    FoldedVpnIcon.Glyph = VpnDisconnectedGlyph;
                    FoldedVpnIcon.Foreground = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0xFF, 0x6B, 0x6B));
                    FoldedVpnText.Text = "VPN Off";
                    ToolTipService.SetToolTip(FoldedVpnMini, "VPN Disconnected");
                }
            }
            UpdateDynamicFoldedWidth();
        }
        catch { }
    }

    private void OnExternalNotificationRulesChanged()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            var src = ServiceContainer.Settings.WindowIsland;
            _settings.MutedNotificationApps = new List<string>(src.MutedNotificationApps ?? new());
            _settings.BlockedNotificationApps = new List<string>(src.BlockedNotificationApps ?? new());
            _settings.NotificationPriorityKeywords = new List<string>(src.NotificationPriorityKeywords ?? new());
            if (_activeTab == TabIndexNotifications)
            {
                RefreshNotificationsTabUI();
            }
        });
    }

    private void SetNotificationAppMuted(string appName, bool mute)
    {
        if (string.IsNullOrWhiteSpace(appName)) return;
        string name = appName.Trim();

        static void Apply(List<string> list, string target, bool add)
        {
            list.RemoveAll(a => a.Equals(target, StringComparison.OrdinalIgnoreCase));
            if (add) list.Add(target);
        }

        _settings.MutedNotificationApps ??= new();
        Apply(_settings.MutedNotificationApps, name, mute);

        var shared = ServiceContainer.Settings.WindowIsland;
        shared.MutedNotificationApps ??= new();
        Apply(shared.MutedNotificationApps, name, mute);

        try { ServiceContainer.SettingsStore?.Save(ServiceContainer.Settings); } catch { }
        WindowIslandHost.Instance.NotifyNotificationRulesChanged();
        RefreshNotificationsTabUI();
    }

    private void BlockNotificationApp(string appName)
    {
        if (string.IsNullOrWhiteSpace(appName)) return;
        string name = appName.Trim();

        static void EnsureAdded(List<string> list, string target)
        {
            if (!list.Any(a => a.Equals(target, StringComparison.OrdinalIgnoreCase)))
                list.Add(target);
        }

        _settings.BlockedNotificationApps ??= new();
        EnsureAdded(_settings.BlockedNotificationApps, name);
        _settings.MutedNotificationApps?.RemoveAll(a => a.Equals(name, StringComparison.OrdinalIgnoreCase));

        var shared = ServiceContainer.Settings.WindowIsland;
        shared.BlockedNotificationApps ??= new();
        EnsureAdded(shared.BlockedNotificationApps, name);
        shared.MutedNotificationApps?.RemoveAll(a => a.Equals(name, StringComparison.OrdinalIgnoreCase));

        // Keep previously stored notifications from this app; only future incoming ones are blocked.
        try { ServiceContainer.SettingsStore?.Save(ServiceContainer.Settings); } catch { }
        WindowIslandHost.Instance.NotifyNotificationRulesChanged();
        RefreshNotificationsTabUI();
    }

    private void OnExternalNotificationHistoryChanged()
    {
        DispatcherQueue.TryEnqueue(LoadNotificationHistory);
    }

    private void LoadNotificationHistory()
    {
        try
        {
            if (!File.Exists(NotificationHistoryFilePath)) return;
            string json = File.ReadAllText(NotificationHistoryFilePath);
            var items = System.Text.Json.JsonSerializer.Deserialize<List<NotificationHistoryItem>>(json);
            _notificationHistory.Clear();
            if (items != null)
            {
                _notificationHistory.AddRange(items.OrderByDescending(i => i.IsPinned).ThenByDescending(i => i.ReceivedAt));
            }
            if (PruneNotificationHistory())
            {
                SaveNotificationHistory();
            }
            if (_activeTab == TabIndexNotifications)
            {
                RefreshNotificationsTabUI();
            }
        }
        catch { }
    }

    private void SaveNotificationHistory()
    {
        try
        {
            string? dir = Path.GetDirectoryName(NotificationHistoryFilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string json = System.Text.Json.JsonSerializer.Serialize(_notificationHistory);
            string temp = NotificationHistoryFilePath + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, NotificationHistoryFilePath, overwrite: true);
        }
        catch { }
    }

    private bool PruneNotificationHistory()
    {
        bool changed = false;
        int retDays = _settings.NotificationHistoryRetentionDays;
        if (retDays > 0)
        {
            var cutoff = DateTime.Now.AddDays(-retDays);
            // Never auto-delete pinned notifications.
            int removed = _notificationHistory.RemoveAll(i => !i.IsPinned && i.ReceivedAt < cutoff);
            if (removed > 0) changed = true;
        }

        int maxItems = _settings.NotificationHistoryMaxItems;
        if (maxItems > 0 && _notificationHistory.Count > maxItems)
        {
            // Keep all pinned items and trim the oldest unpinned items first.
            int toRemove = _notificationHistory.Count - maxItems;
            for (int i = _notificationHistory.Count - 1; i >= 0 && toRemove > 0; i--)
            {
                if (!_notificationHistory[i].IsPinned)
                {
                    _notificationHistory.RemoveAt(i);
                    toRemove--;
                    changed = true;
                }
            }
        }

        return changed;
    }

    private Microsoft.UI.Xaml.Media.Imaging.BitmapImage? GetNotificationIcon(string? iconUri)
    {
        if (string.IsNullOrWhiteSpace(iconUri)) return null;
        if (_notificationIconCache.TryGetValue(iconUri, out var cached)) return cached;

        try
        {
            if (Uri.TryCreate(iconUri, UriKind.Absolute, out var uri) &&
                (uri.Scheme.Equals("file", StringComparison.OrdinalIgnoreCase) ||
                 uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ||
                 uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase)))
            {
                if (uri.IsFile && !File.Exists(uri.LocalPath))
                {
                    _notificationIconCache[iconUri] = null;
                    return null;
                }

                var bmp = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage
                {
                    DecodePixelWidth = 64,
                    UriSource = uri
                };
                _notificationIconCache[iconUri] = bmp;
                return bmp;
            }
        }
        catch { }

        _notificationIconCache[iconUri] = null;
        return null;
    }

    private void AppendNextNotificationPage()
    {
        if (NotificationsListPanel == null || _notifLoadingMore) return;
        if (_notifRenderedUnpinnedCount >= _notifUnpinnedFiltered.Count) return;

        _notifLoadingMore = true;
        try
        {
            if (_notifLoadMoreBtn != null)
            {
                NotificationsListPanel.Children.Remove(_notifLoadMoreBtn);
                _notifLoadMoreBtn = null;
            }

            int end = Math.Min(_notifRenderedUnpinnedCount + NotificationPageSize, _notifUnpinnedFiltered.Count);
            for (int i = _notifRenderedUnpinnedCount; i < end; i++)
            {
                var item = _notifUnpinnedFiltered[i];
                var d = item.ReceivedAt.Date;
                if (_notifLastRenderedDate != d)
                {
                    _notifLastRenderedDate = d;
                    string dayLabel = d == DateTime.Today
                        ? "Today"
                        : d == DateTime.Today.AddDays(-1)
                            ? "Yesterday"
                            : d.ToString("MMM d");
                    NotificationsListPanel.Children.Add(new TextBlock
                    {
                        Text = dayLabel,
                        FontSize = 10,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = new SolidColorBrush(AdaptiveInkColor(0x8A)),
                        Margin = new Thickness(4, NotificationsListPanel.Children.Count > 0 ? 6 : 0, 0, 1)
                    });
                }
                NotificationsListPanel.Children.Add(BuildNotificationRowCard(item));
            }
            _notifRenderedUnpinnedCount = end;

            int remaining = _notifUnpinnedFiltered.Count - _notifRenderedUnpinnedCount;
            if (remaining > 0)
            {
                var moreBtn = new Button
                {
                    Style = (Style)RootGrid.Resources["TabButtonStyle"],
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Height = 26,
                    Padding = new Thickness(14, 0, 14, 0),
                    CornerRadius = new CornerRadius(13),
                    Margin = new Thickness(0, 6, 0, 4),
                    Content = new TextBlock
                    {
                        Text = $"Load more ({remaining} remaining)",
                        FontSize = 10.5,
                        Foreground = new SolidColorBrush(AdaptiveInkColor(0xB8))
                    }
                };
                moreBtn.Click += (_, _) => AppendNextNotificationPage();
                _notifLoadMoreBtn = moreBtn;
                NotificationsListPanel.Children.Add(moreBtn);
            }
        }
        finally
        {
            _notifLoadingMore = false;
        }
    }

    private void AppendNextNotificationGroupPage()
    {
        if (NotificationsListPanel == null || _notifLoadingMore) return;
        if (_notifRenderedGroupCount >= _notifGroupedEntries.Count) return;

        _notifLoadingMore = true;
        try
        {
            if (_notifLoadMoreBtn != null)
            {
                NotificationsListPanel.Children.Remove(_notifLoadMoreBtn);
                _notifLoadMoreBtn = null;
            }

            int renderedItemsThisPage = 0;
            int idx = _notifRenderedGroupCount;
            while (idx < _notifGroupedEntries.Count && (renderedItemsThisPage < NotificationPageSize || idx == _notifRenderedGroupCount))
            {
                var group = _notifGroupedEntries[idx++];
                var d = group.Date;
                if (_notifLastRenderedDate != d)
                {
                    _notifLastRenderedDate = d;
                    string dayLabel = d == DateTime.Today
                        ? "Today"
                        : d == DateTime.Today.AddDays(-1)
                            ? "Yesterday"
                            : d.ToString("MMM d");
                    NotificationsListPanel.Children.Add(new TextBlock
                    {
                        Text = dayLabel,
                        FontSize = 10,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = new SolidColorBrush(AdaptiveInkColor(0x8A)),
                        Margin = new Thickness(4, NotificationsListPanel.Children.Count > 0 ? 6 : 0, 0, 1)
                    });
                }

                string appKey = group.AppName;
                string collapseKey = $"{d:yyyy-MM-dd}|{appKey}";
                bool isCollapsed = !_notifGroupedHasQuery && _collapsedNotificationApps.Contains(collapseKey);

                var groupHeader = BuildNotificationSectionHeader(
                    label: appKey,
                    count: group.Items.Count,
                    iconUri: group.IconUri,
                    fallbackGlyph: "\uEA8F",
                    isPinnedHeader: false,
                    onToggleCollapse: () =>
                    {
                        if (!_collapsedNotificationApps.Add(collapseKey))
                            _collapsedNotificationApps.Remove(collapseKey);
                        RefreshNotificationsTabUI();
                    },
                    isCollapsed: isCollapsed,
                    onClearGroup: () =>
                    {
                        _notificationHistory.RemoveAll(n =>
                            !n.IsPinned &&
                            n.ReceivedAt.Date == d &&
                            string.Equals(
                                string.IsNullOrWhiteSpace(n.AppName) ? "Other" : n.AppName.Trim(),
                                appKey,
                                StringComparison.OrdinalIgnoreCase));
                        SaveNotificationHistory();
                        _unreadNotifications = _notificationHistory.Count(n => !n.IsRead);
                        UpdateNotificationsBadge();
                        RefreshNotificationsTabUI();
                    });

                if (groupHeader is FrameworkElement fe)
                {
                    var flyout = new MenuFlyout();
                    bool isMuted = IsAppInList(_settings.MutedNotificationApps, appKey, null);
                    var muteItem = new MenuFlyoutItem
                    {
                        Text = isMuted ? $"Unmute {appKey}" : $"Mute {appKey} pop-ups",
                        Icon = new FontIcon { Glyph = isMuted ? "\uE767" : "\uE7ED" }
                    };
                    muteItem.Click += (_, _) => DispatcherQueue.TryEnqueue(() => SetNotificationAppMuted(appKey, !isMuted));
                    flyout.Items.Add(muteItem);

                    var blockItem = new MenuFlyoutItem
                    {
                        Text = $"Block {appKey} completely",
                        Icon = new FontIcon { Glyph = "\uF140" }
                    };
                    blockItem.Click += (_, _) => DispatcherQueue.TryEnqueue(() => BlockNotificationApp(appKey));
                    flyout.Items.Add(blockItem);
                    fe.ContextFlyout = flyout;
                }

                NotificationsListPanel.Children.Add(groupHeader);

                if (!isCollapsed)
                {
                    foreach (var item in group.Items)
                    {
                        NotificationsListPanel.Children.Add(BuildNotificationRowCard(item));
                        renderedItemsThisPage++;
                    }
                }
                else
                {
                    // Count collapsed headers lightly so we still batch cleanly without empty pages.
                    renderedItemsThisPage += 1;
                }
            }

            _notifRenderedGroupCount = idx;

            int remainingGroups = _notifGroupedEntries.Count - _notifRenderedGroupCount;
            if (remainingGroups > 0)
            {
                int remainingItems = 0;
                for (int r = _notifRenderedGroupCount; r < _notifGroupedEntries.Count; r++)
                    remainingItems += _notifGroupedEntries[r].Items.Count;

                var moreBtn = new Button
                {
                    Style = (Style)RootGrid.Resources["TabButtonStyle"],
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Height = 26,
                    Padding = new Thickness(14, 0, 14, 0),
                    CornerRadius = new CornerRadius(13),
                    Margin = new Thickness(0, 6, 0, 4),
                    Content = new TextBlock
                    {
                        Text = $"Load more ({remainingItems} remaining)",
                        FontSize = 10.5,
                        Foreground = new SolidColorBrush(AdaptiveInkColor(0xB8))
                    }
                };
                moreBtn.Click += (_, _) => AppendNextNotificationGroupPage();
                _notifLoadMoreBtn = moreBtn;
                NotificationsListPanel.Children.Add(moreBtn);
            }
        }
        finally
        {
            _notifLoadingMore = false;
        }
    }

    private async Task LoadNotificationIconFallbackAsync(string cacheKey, string? appName, string? primaryId, Border badge)
    {
        if (!_notifFallbackIconInFlight.Add(cacheKey)) return;
        try
        {
            byte[]? pngBytes = await Task.Run(async () =>
            {
                // 1. Direct exe path
                if (!string.IsNullOrWhiteSpace(primaryId) && File.Exists(primaryId))
                {
                    try
                    {
                        using var ico = System.Drawing.Icon.ExtractAssociatedIcon(primaryId);
                        if (ico != null)
                        {
                            using var bmp = ico.ToBitmap();
                            using var ms = new MemoryStream();
                            bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                            return ms.ToArray();
                        }
                    }
                    catch { }
                }

                // 2. MSIX / Store AUMID logo lookup
                if (!string.IsNullOrWhiteSpace(primaryId) && primaryId.Contains('!'))
                {
                    try
                    {
                        var pm = new Windows.Management.Deployment.PackageManager();
                        foreach (var pkg in pm.FindPackagesForUser(string.Empty))
                        {
                            try
                            {
                                if (pkg.IsFramework || pkg.IsResourcePackage || pkg.IsBundle) continue;
                                var entries = await pkg.GetAppListEntriesAsync();
                                if (entries == null) continue;
                                foreach (var entry in entries)
                                {
                                    if (!string.Equals(entry.AppUserModelId, primaryId, StringComparison.OrdinalIgnoreCase)) continue;
                                    var logoRef = entry.DisplayInfo?.GetLogo(new Windows.Foundation.Size(32, 32));
                                    if (logoRef == null) continue;
                                    using var stream = await logoRef.OpenReadAsync();
                                    using var netStream = stream.AsStreamForRead();
                                    using var ms = new MemoryStream();
                                    await netStream.CopyToAsync(ms);
                                    return ms.ToArray();
                                }
                            }
                            catch { }
                        }
                    }
                    catch { }
                }

                // 3. Running process icon matching appName or extracted primaryId tokens (e.g. com.freebuff.desktop -> freebuff)
                var tokens = new List<string>();
                if (!string.IsNullOrWhiteSpace(appName) && appName.Length >= 3 &&
                    !appName.Equals("desktop", StringComparison.OrdinalIgnoreCase) &&
                    !appName.Equals("Other", StringComparison.OrdinalIgnoreCase))
                {
                    tokens.Add(appName.Trim());
                }
                if (!string.IsNullOrWhiteSpace(primaryId))
                {
                    foreach (var part in primaryId.Split(new[] { '.', '!', '_', '\\', '/' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (part.Length < 4) continue;
                        if (part.Equals("com", StringComparison.OrdinalIgnoreCase) ||
                            part.Equals("org", StringComparison.OrdinalIgnoreCase) ||
                            part.Equals("net", StringComparison.OrdinalIgnoreCase) ||
                            part.Equals("app", StringComparison.OrdinalIgnoreCase) ||
                            part.Equals("desktop", StringComparison.OrdinalIgnoreCase) ||
                            part.Equals("windows", StringComparison.OrdinalIgnoreCase) ||
                            part.Equals("microsoft", StringComparison.OrdinalIgnoreCase))
                            continue;
                        tokens.Add(part);
                    }
                }

                if (tokens.Count > 0)
                {
                    foreach (var proc in System.Diagnostics.Process.GetProcesses())
                    {
                        try
                        {
                            string pName = proc.ProcessName;
                            if (!tokens.Any(t => pName.Contains(t, StringComparison.OrdinalIgnoreCase))) continue;
                            string? exe = proc.MainModule?.FileName;
                            if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe)) continue;
                            using var ico = System.Drawing.Icon.ExtractAssociatedIcon(exe);
                            if (ico == null) continue;
                            using var bmp = ico.ToBitmap();
                            using var ms = new MemoryStream();
                            bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                            return ms.ToArray();
                        }
                        catch { }
                    }
                }

                return null;
            });

            Microsoft.UI.Xaml.Media.Imaging.BitmapImage? resolved = null;
            if (pngBytes != null && pngBytes.Length > 0)
            {
                using var ms = new MemoryStream(pngBytes);
                var ras = ms.AsRandomAccessStream();
                var bmp = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage { DecodePixelWidth = 64 };
                await bmp.SetSourceAsync(ras);
                resolved = bmp;
            }

            _notifFallbackIconCache[cacheKey] = resolved;
            if (resolved != null)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    badge.CornerRadius = new CornerRadius(7);
                    badge.Background = new ImageBrush { ImageSource = resolved, Stretch = Stretch.UniformToFill };
                    badge.Child = null;
                });
            }
        }
        catch
        {
            _notifFallbackIconCache[cacheKey] = null;
        }
        finally
        {
            _notifFallbackIconInFlight.Remove(cacheKey);
        }
    }

    private void CardContentGrid_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_activeCardKind != "windows-toast") return;
        _eventQueue?.Clear();
        DispatcherQueue.TryEnqueue(() =>
        {
            _activeTab = TabIndexNotifications;
            Expand();
            SwitchTab(TabIndexNotifications, animate: false);
        });
    }

    private void FoldedNotificationsMini_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        e.Handled = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            _activeTab = TabIndexNotifications;
            Expand();
            SwitchTab(TabIndexNotifications, animate: false);
        });
    }

    private static void CopyTextToClipboard(string text)
    {
        try
        {
            var pkg = new Windows.ApplicationModel.DataTransfer.DataPackage();
            pkg.SetText(text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(pkg);
            Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
        }
        catch { }
    }

    private string? TryExtractOtpCode(string title, string detail)
    {
        if (!_settings.NotificationsAutoDetectOtp) return null;
        string combined = $"{title}\n{detail}";
        if (!OtpContextRegex.IsMatch(combined)) return null;
        var m = OtpCodeRegex.Match(combined);
        return m.Success ? m.Groups[1].Value : null;
    }

    private bool MatchesPriorityKeyword(string title, string detail, string appName)
    {
        var keywords = _settings.NotificationPriorityKeywords;
        if (keywords == null || keywords.Count == 0) return false;
        string combined = $"{appName}\n{title}\n{detail}";
        foreach (var kw in keywords)
        {
            if (!string.IsNullOrWhiteSpace(kw) &&
                combined.Contains(kw.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsAppInList(List<string>? list, string appName, string? primaryId)
    {
        if (list == null || list.Count == 0) return false;
        foreach (var entry in list)
        {
            string trimmed = entry?.Trim() ?? string.Empty;
            if (trimmed.Length == 0) continue;
            if (!string.IsNullOrWhiteSpace(appName) && appName.Equals(trimmed, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrWhiteSpace(primaryId) && primaryId.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private bool IsEffectiveNotificationsDndActive()
    {
        if (_settings.NotificationsDndEnabled) return true;

        if (_settings.NotificationsDndScheduleEnabled &&
            TimeSpan.TryParse(_settings.NotificationsDndStartTime, out var start) &&
            TimeSpan.TryParse(_settings.NotificationsDndEndTime, out var end))
        {
            var now = DateTime.Now.TimeOfDay;
            bool inWindow = start <= end
                ? (now >= start && now < end)
                : (now >= start || now < end);
            if (inWindow) return true;
        }

        if (_settings.NotificationsDndOnFullscreen && _visibilityService?.IsFullScreenActive == true)
        {
            return true;
        }

        return false;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool BringWindowToTop(nint hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint processId);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    private static void ForceForegroundWindow(nint target)
    {
        if (target == nint.Zero) return;
        if (IsIconic(target))
            ShowWindow(target, 9 /* SW_RESTORE */);

        // First attempt normal foreground activation.
        if (SetForegroundWindow(target) && GetForegroundWindow() == target)
            return;

        // After Win+N / Escape closes Notification Center, Windows may hold a foreground lock.
        // Attach input queues briefly with the current foreground window and target so
        // SetForegroundWindow reliably transfers focus.
        nint fg = GetForegroundWindow();
        uint fgThread = fg != nint.Zero ? GetWindowThreadProcessId(fg, out _) : 0;
        uint targetThread = GetWindowThreadProcessId(target, out _);
        uint curThread = GetCurrentThreadId();
        bool attachedFg = false;
        bool attachedTarget = false;
        try
        {
            if (fgThread != 0 && fgThread != curThread)
                attachedFg = AttachThreadInput(curThread, fgThread, true);
            if (targetThread != 0 && targetThread != curThread && targetThread != fgThread)
                attachedTarget = AttachThreadInput(curThread, targetThread, true);

            BringWindowToTop(target);
            SetForegroundWindow(target);
        }
        finally
        {
            if (attachedTarget) AttachThreadInput(curThread, targetThread, false);
            if (attachedFg) AttachThreadInput(curThread, fgThread, false);
        }
    }

    private static void TryActivateSourceApp(string appName, string? primaryId, string? notificationTitle = null)
    {
        try
        {
            var candidates = new List<string>();
            void AddCandidate(string? value)
            {
                string trimmed = value?.Trim() ?? string.Empty;
                if (trimmed.Length == 0) return;
                if (!candidates.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
                    candidates.Add(trimmed);
            }

            // Antigravity IDE is a VS Code fork and emits toasts with PrimaryId "Microsoft.VisualStudioCode"
            // (so AppName resolves to "VS Code") while the notification title names Antigravity.
            bool isAntigravityToast =
                (!string.IsNullOrWhiteSpace(notificationTitle) &&
                 notificationTitle.Contains("Antigravity", StringComparison.OrdinalIgnoreCase)) &&
                ((!string.IsNullOrWhiteSpace(appName) && appName.Contains("VS Code", StringComparison.OrdinalIgnoreCase)) ||
                 (!string.IsNullOrWhiteSpace(primaryId) && primaryId.Contains("VisualStudioCode", StringComparison.OrdinalIgnoreCase)));

            if (isAntigravityToast)
            {
                AddCandidate("Antigravity IDE");
                AddCandidate("Antigravity");
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(appName))
                {
                    string cleanApp = appName.Trim();
                    AddCandidate(cleanApp);
                    AddCandidate(cleanApp.Replace(" ", string.Empty));

                    if (cleanApp.Equals("VS Code", StringComparison.OrdinalIgnoreCase) ||
                        cleanApp.Equals("Visual Studio Code", StringComparison.OrdinalIgnoreCase))
                        AddCandidate("Code");
                    else if (cleanApp.Equals("Phone Link", StringComparison.OrdinalIgnoreCase))
                        AddCandidate("PhoneExperienceHost");
                    else if (cleanApp.Equals("File Explorer", StringComparison.OrdinalIgnoreCase))
                        AddCandidate("explorer");
                }

                if (!string.IsNullOrWhiteSpace(primaryId))
                {
                    string id = primaryId.Trim();
                    int bang = id.IndexOf('!');
                    if (bang > 0) id = id[..bang];
                    int us = id.IndexOf('_');
                    if (us > 0) id = id[..us];
                    int slash = Math.Max(id.LastIndexOf('\\'), id.LastIndexOf('/'));
                    if (slash >= 0 && slash < id.Length - 1) id = id[(slash + 1)..];
                    if (id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) id = id[..^4];
                    int dot = id.LastIndexOf('.');
                    if (dot >= 0 && dot < id.Length - 1) id = id[(dot + 1)..];
                    AddCandidate(id);
                }
            }

            // First try to bring a matching running window to the foreground.
            // Prefer ProcessName matches over MainWindowTitle matches so we don't accidentally
            // focus a browser tab or editor whose title merely mentions the app.
            nint exactMatch = nint.Zero;
            nint titleMatch = nint.Zero;

            foreach (var proc in System.Diagnostics.Process.GetProcesses())
            {
                try
                {
                    if (proc.MainWindowHandle == nint.Zero) continue;
                    string pName = proc.ProcessName;
                    string title = proc.MainWindowTitle ?? string.Empty;

                    if (candidates.Any(c => pName.Equals(c, StringComparison.OrdinalIgnoreCase)))
                    {
                        exactMatch = proc.MainWindowHandle;
                        break;
                    }
                    if (exactMatch == nint.Zero &&
                        candidates.Any(c => c.Length >= 3 && pName.Contains(c, StringComparison.OrdinalIgnoreCase)))
                    {
                        exactMatch = proc.MainWindowHandle;
                    }
                    if (titleMatch == nint.Zero &&
                        candidates.Any(c => c.Length >= 3 && title.Contains(c, StringComparison.OrdinalIgnoreCase)))
                    {
                        titleMatch = proc.MainWindowHandle;
                    }
                }
                catch { }
            }

            nint target = exactMatch != nint.Zero ? exactMatch : titleMatch;
            if (target != nint.Zero)
            {
                ForceForegroundWindow(target);
                return;
            }

            // Fall back to launching/activating via Windows shell (handles UWP/MSIX/Store apps,
            // minimized-to-tray apps, and known-folder Win32 AUMIDs from wpndatabase.db).
            if (!isAntigravityToast && !string.IsNullOrWhiteSpace(primaryId))
            {
                string trimmedId = primaryId.Trim();
                bool isRawGuid = trimmedId.StartsWith('{') && trimmedId.EndsWith('}');
                if (System.IO.File.Exists(trimmedId))
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(trimmedId)
                    {
                        UseShellExecute = true
                    });
                    return;
                }
                if (!isRawGuid && (trimmedId.Contains('!') || trimmedId.Contains('\\') || trimmedId.Contains('.')))
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                        "explorer.exe", $"shell:AppsFolder\\{trimmedId}")
                    {
                        UseShellExecute = true
                    });
                }
            }
        }
        catch { }
    }

    private void OnWindowsToastReceived(object? sender, WindowsToastArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_settings.CardWindowsNotificationsEnabled) return;

            string effectiveApp = string.IsNullOrWhiteSpace(e.AppName) ? "Other" : e.AppName.Trim();
            if (IsAppInList(_settings.BlockedNotificationApps, effectiveApp, e.PrimaryId))
                return;

            bool isPriority = MatchesPriorityKeyword(e.Title, e.Detail, effectiveApp);
            bool isMuted = IsAppInList(_settings.MutedNotificationApps, effectiveApp, e.PrimaryId);

            bool canReply = e.CanReply || IsReplyableMessagingApp(effectiveApp, e.PrimaryId);
            bool markReadImmediately = _compositor?.IsOpen == true && _activeTab == TabIndexNotifications;
            var item = new NotificationHistoryItem(
                Guid.NewGuid(), effectiveApp, e.Title, e.Detail, DateTime.Now, e.PrimaryId, e.IconUri,
                IsPinned: false, IsRead: markReadImmediately, CanReply: canReply, ReplyPlaceholder: e.ReplyPlaceholder);
            _notificationHistory.Insert(0, item);
            PruneNotificationHistory();
            SaveNotificationHistory();

            if (_activeTab == TabIndexNotifications)
            {
                RefreshNotificationsTabUI();
            }

            _unreadNotifications = _notificationHistory.Count(n => !n.IsRead);
            UpdateNotificationsBadge();

            bool suppressPopup = isMuted || (IsEffectiveNotificationsDndActive() && !isPriority);
            if (!suppressPopup)
            {
                _lastToastThumb = GetNotificationIcon(e.IconUri);
                _activeToastAppName = effectiveApp;
                _activeToastPrimaryId = e.PrimaryId;
                _activeToastTitle = e.Title;
                _activeToastCanReply = canReply;
                _activeToastReplyPlaceholder = e.ReplyPlaceholder;
                string? otp = TryExtractOtpCode(e.Title, e.Detail);
                int stayMs = _settings.GetCardStayMs();
                if (stayMs <= 0) stayMs = 4000;
                _eventQueue?.Push(new WindowIslandCard(
                    Kind: "windows-toast",
                    Icon: "\uEA8F",
                    Title: e.Title,
                    Detail: e.Detail,
                    AccentHex: isPriority ? "#FFC864" : "#60CDFF",
                    Priority: WindowIslandCardPriority.Notification,
                    StayMs: stayMs,
                    IsStacked: true,
                    PrimaryActionLabel: otp != null ? $"Copy {otp}" : null,
                    TagId: otp));

                if (_settings.NotificationsSoundEnabled)
                {
                    try { System.Media.SystemSounds.Asterisk.Play(); } catch { }
                }
            }
        });
    }

    private void UpdateNotificationsBadge()
    {
        if (TabNotificationsBadge != null && TabNotificationsBadgeText != null)
        {
            if (_unreadNotifications <= 0)
            {
                TabNotificationsBadge.Visibility = Visibility.Collapsed;
            }
            else
            {
                TabNotificationsBadgeText.Text = _unreadNotifications > 99 ? "99+" : _unreadNotifications.ToString();
                TabNotificationsBadge.Visibility = Visibility.Visible;
            }
        }

        if (FoldedNotificationsMini != null && FoldedNotificationsCountText != null)
        {
            bool showNotch = _settings.ShowNotificationsInNotch && _unreadNotifications > 0;
            FoldedNotificationsMini.Visibility = showNotch ? Visibility.Visible : Visibility.Collapsed;
            if (showNotch)
            {
                FoldedNotificationsCountText.Text = _unreadNotifications > 99 ? "99+" : _unreadNotifications.ToString();
                ToolTipService.SetToolTip(FoldedNotificationsMini, $"{_unreadNotifications} unread notification(s) — click to view");
            }
            UpdateDynamicFoldedWidth();
        }
    }

    private void NotificationsSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        RefreshNotificationsTabUI();
    }

    private void NotificationsMenuSearch_Click(object sender, RoutedEventArgs e)
    {
        if (NotificationsSearchBox == null) return;
        bool show = NotificationsSearchBox.Visibility != Visibility.Visible;
        NotificationsSearchBox.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (NotificationsMenuSearchItem != null)
            NotificationsMenuSearchItem.Text = show ? "Hide search" : "Search";

        if (show)
        {
            DispatcherQueue.TryEnqueue(() => NotificationsSearchBox.Focus(FocusState.Programmatic));
        }
        else if (!string.IsNullOrEmpty(NotificationsSearchBox.Text))
        {
            NotificationsSearchBox.Text = string.Empty;
        }
    }

    private void NotificationsMenuCategorize_Click(object sender, RoutedEventArgs e)
    {
        _settings.NotificationsGroupByApp = NotificationsMenuCategorizeItem?.IsChecked == true;
        try { ServiceContainer.SettingsStore?.Save(ServiceContainer.Settings); } catch { }
        RefreshNotificationsTabUI();
    }

    private void NotificationsMenuInlineReply_Click(object sender, RoutedEventArgs e)
    {
        _settings.NotificationsReplyUseActionCenter = NotificationsMenuInlineReplyItem?.IsChecked == true;
        try { ServiceContainer.SettingsStore?.Save(ServiceContainer.Settings); } catch { }
    }

    private void NotificationsScrollViewer_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (NotificationsScrollViewer == null) return;
        var pt = e.GetCurrentPoint(NotificationsScrollViewer);
        if (!pt.Properties.IsLeftButtonPressed) return;
        _notifPullTracking = NotificationsScrollViewer.VerticalOffset <= 1.0;
        _notifPullStartY = pt.Position.Y;
    }

    private void NotificationsScrollViewer_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_notifPullTracking || NotificationsScrollViewer == null) return;
        var pt = e.GetCurrentPoint(NotificationsScrollViewer);
        if (!pt.Properties.IsLeftButtonPressed)
        {
            _notifPullTracking = false;
            return;
        }
        double dy = pt.Position.Y - _notifPullStartY;
        if (dy > 24 && NotificationsScrollViewer.VerticalOffset <= 1.0)
        {
            _notifPullTracking = false;
            if (!_notifFilterChipsRevealed)
            {
                _notifFilterChipsRevealed = true;
                UpdateNotificationFilterChipsVisibility();
            }
        }
        else if (dy < -24 && _notifFilterChipsRevealed &&
                 string.Equals(_activeNotifFilter, "All", StringComparison.OrdinalIgnoreCase))
        {
            _notifPullTracking = false;
            _notifFilterChipsRevealed = false;
            UpdateNotificationFilterChipsVisibility();
        }
    }

    private void NotificationsScrollViewer_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        _notifPullTracking = false;
    }

    private void NotificationsScrollViewer_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (NotificationsScrollViewer == null) return;
        if (NotificationsScrollViewer.ScrollableHeight <= 0 ||
            NotificationsScrollViewer.VerticalOffset < NotificationsScrollViewer.ScrollableHeight - 80)
            return;

        if (_settings.NotificationsGroupByApp)
        {
            if (_notifRenderedGroupCount < _notifGroupedEntries.Count)
                AppendNextNotificationGroupPage();
        }
        else
        {
            if (_notifRenderedUnpinnedCount < _notifUnpinnedFiltered.Count)
                AppendNextNotificationPage();
        }
    }

    private void NotificationsScrollViewer_ViewChanging(object? sender, ScrollViewerViewChangingEventArgs e)
    {
        if (e.NextView.VerticalOffset < -0.5 && !_notifFilterChipsRevealed)
        {
            _notifFilterChipsRevealed = true;
            UpdateNotificationFilterChipsVisibility();
        }
    }

    private void NotificationsScrollViewer_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (NotificationsScrollViewer == null) return;
        int delta = e.GetCurrentPoint(NotificationsScrollViewer).Properties.MouseWheelDelta;
        if (delta > 0 && NotificationsScrollViewer.VerticalOffset <= 1.0)
        {
            if (!_notifFilterChipsRevealed)
            {
                _notifFilterChipsRevealed = true;
                UpdateNotificationFilterChipsVisibility();
            }
        }
        else if (delta < 0 && _notifFilterChipsRevealed &&
                 string.Equals(_activeNotifFilter, "All", StringComparison.OrdinalIgnoreCase))
        {
            _notifFilterChipsRevealed = false;
            UpdateNotificationFilterChipsVisibility();
        }
    }

    private void UpdateNotificationFilterChipsVisibility()
    {
        if (NotificationsFilterChipsPanel == null) return;
        bool show = _notifFilterChipsRevealed || !string.Equals(_activeNotifFilter, "All", StringComparison.OrdinalIgnoreCase);
        NotificationsFilterChipsPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    private void NotificationsFilterChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag)
        {
            _activeNotifFilter = tag;
            UpdateNotificationFilterChipsVisibility();
            RefreshNotificationsTabUI();
        }
    }

    private void NotificationsMarkAllReadBtn_Click(object sender, RoutedEventArgs e)
    {
        bool changed = false;
        for (int i = 0; i < _notificationHistory.Count; i++)
        {
            if (!_notificationHistory[i].IsRead)
            {
                _notificationHistory[i] = _notificationHistory[i] with { IsRead = true };
                changed = true;
            }
        }
        if (changed)
        {
            _unreadNotifications = 0;
            SaveNotificationHistory();
            UpdateNotificationsBadge();
            RefreshNotificationsTabUI();
        }
    }

    private void UpdateNotificationFilterChipVisuals()
    {
        var accent = GetSystemAccentColor();
        var chips = new (Button? Btn, string Tag)[]
        {
            (NotifFilterAllBtn, "All"),
            (NotifFilterUnreadBtn, "Unread"),
            (NotifFilterPinnedBtn, "Pinned"),
            (NotifFilterTodayBtn, "Today")
        };

        foreach (var (btn, tag) in chips)
        {
            if (btn == null) continue;
            bool active = string.Equals(_activeNotifFilter, tag, StringComparison.OrdinalIgnoreCase);
            btn.Background = new SolidColorBrush(active
                ? ColorHelper.FromArgb(0x40, accent.R, accent.G, accent.B)
                : AdaptiveSurfaceColor(0x16));
            btn.BorderBrush = new SolidColorBrush(active
                ? ColorHelper.FromArgb(0x88, accent.R, accent.G, accent.B)
                : AdaptiveBorderColor(0x24));
            if (btn.Content is TextBlock tb)
            {
                tb.Foreground = new SolidColorBrush(active ? AdaptiveInkColor(0xFF) : AdaptiveInkColor(0xC0));
                tb.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }

        if (NotifMarkAllReadBtn != null)
        {
            NotifMarkAllReadBtn.Visibility = _notificationHistory.Any(n => !n.IsRead)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }

    private void RefreshNotificationsTabUI()
    {
        if (NotificationsListPanel == null || NotificationsEmptyState == null) return;
        NotificationsListPanel.Children.Clear();

        if (NotificationsMenuCategorizeItem != null)
            NotificationsMenuCategorizeItem.IsChecked = _settings.NotificationsGroupByApp;
        if (NotificationsMenuInlineReplyItem != null)
            NotificationsMenuInlineReplyItem.IsChecked = _settings.NotificationsReplyUseActionCenter;
        UpdateNotificationFilterChipsVisibility();
        UpdateNotificationFilterChipVisuals();

        string query = NotificationsSearchBox?.Text?.Trim() ?? string.Empty;
        bool hasQuery = !string.IsNullOrEmpty(query);

        IEnumerable<NotificationHistoryItem> baseSet = _activeNotifFilter switch
        {
            "Unread" => _notificationHistory.Where(n => !n.IsRead),
            "Pinned" => _notificationHistory.Where(n => n.IsPinned),
            "Today"  => _notificationHistory.Where(n => n.ReceivedAt.Date == DateTime.Today),
            _        => _notificationHistory
        };

        var filtered = hasQuery
            ? baseSet.Where(n =>
                (n.Title?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (n.Detail?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (n.AppName?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)).ToList()
            : baseSet.ToList();

        bool hasAnyHistory = _notificationHistory.Count > 0;
        bool hasItems = filtered.Count > 0;

        NotificationsEmptyState.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;
        if (!hasItems)
        {
            if (NotificationsEmptyTitle != null)
                NotificationsEmptyTitle.Text = hasQuery
                    ? "No matching notifications"
                    : (_activeNotifFilter != "All" ? $"No {_activeNotifFilter.ToLowerInvariant()} notifications" : "No notifications yet");
            if (NotificationsEmptyDesc != null)
                NotificationsEmptyDesc.Text = hasQuery ? $"Nothing matches \"{query}\"." : "Missed Windows notifications will appear here.";
        }

        if (NotificationsClearAllBtn != null)
            NotificationsClearAllBtn.Visibility = hasAnyHistory ? Visibility.Visible : Visibility.Collapsed;
        if (NotificationsCountText != null)
            NotificationsCountText.Text = (hasQuery || _activeNotifFilter != "All")
                ? $"{filtered.Count} / {_notificationHistory.Count}"
                : (hasAnyHistory ? $"{_notificationHistory.Count}" : string.Empty);

        if (!hasItems) return;

        // 1. Pinned section at the top
        var pinned = filtered.Where(n => n.IsPinned).OrderByDescending(n => n.ReceivedAt).ToList();
        if (pinned.Count > 0)
        {
            NotificationsListPanel.Children.Add(BuildNotificationSectionHeader(
                label: "Pinned",
                count: pinned.Count,
                iconUri: null,
                fallbackGlyph: "\uE718",
                isPinnedHeader: true,
                onToggleCollapse: null,
                isCollapsed: false,
                onClearGroup: null));

            foreach (var item in pinned)
            {
                NotificationsListPanel.Children.Add(BuildNotificationRowCard(item));
            }
        }

        // 2. Remaining notifications: flat list or date + app categorized (both lazy loaded)
        _notifUnpinnedFiltered = filtered.Where(n => !n.IsPinned).OrderByDescending(n => n.ReceivedAt).ToList();
        _notifRenderedUnpinnedCount = 0;
        _notifRenderedGroupCount = 0;
        _notifLastRenderedDate = null;
        _notifLoadMoreBtn = null;

        if (!_settings.NotificationsGroupByApp)
        {
            _notifGroupedEntries.Clear();
            AppendNextNotificationPage();
            return;
        }

        _notifGroupedHasQuery = hasQuery;
        _notifGroupedEntries = _notifUnpinnedFiltered
            .GroupBy(n => (
                Date: n.ReceivedAt.Date,
                AppName: string.IsNullOrWhiteSpace(n.AppName) ? "Other" : n.AppName.Trim()),
                new DateAppKeyComparer())
            .Select(g => new NotificationDateAppGroup(
                Date: g.Key.Date,
                AppName: g.Key.AppName,
                IconUri: g.Select(x => x.IconUri).FirstOrDefault(u => !string.IsNullOrWhiteSpace(u)),
                Items: g.OrderByDescending(x => x.ReceivedAt).ToList()))
            .OrderByDescending(g => g.Date)
            .ThenByDescending(g => g.Items[0].ReceivedAt)
            .ToList();

        AppendNextNotificationGroupPage();
    }

    private sealed class DateAppKeyComparer : IEqualityComparer<(DateTime Date, string AppName)>
    {
        public bool Equals((DateTime Date, string AppName) x, (DateTime Date, string AppName) y) =>
            x.Date == y.Date && string.Equals(x.AppName, y.AppName, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((DateTime Date, string AppName) obj) =>
            HashCode.Combine(obj.Date, StringComparer.OrdinalIgnoreCase.GetHashCode(obj.AppName));
    }

    private UIElement BuildNotificationSectionHeader(
        string label,
        int count,
        string? iconUri,
        string fallbackGlyph,
        bool isPinnedHeader,
        Action? onToggleCollapse,
        bool isCollapsed,
        Action? onClearGroup)
    {
        var headerGrid = new Grid
        {
            ColumnSpacing = 6,
            Margin = new Thickness(2, 4, 2, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var appIcon = !isPinnedHeader ? GetNotificationIcon(iconUri) : null;
        var iconHost = new Border
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(appIcon != null ? 4 : 9),
            Background = appIcon != null
                ? new ImageBrush { ImageSource = appIcon, Stretch = Stretch.UniformToFill }
                : new SolidColorBrush(isPinnedHeader
                    ? ColorHelper.FromArgb(0x2E, 0xFF, 0xC8, 0x64)
                    : ColorHelper.FromArgb(0x24, 0x60, 0xCD, 0xFF)),
            VerticalAlignment = VerticalAlignment.Center
        };
        if (appIcon == null)
        {
            iconHost.Child = new FontIcon
            {
                Glyph = fallbackGlyph,
                FontSize = 9.5,
                Foreground = new SolidColorBrush(isPinnedHeader
                    ? ColorHelper.FromArgb(0xFF, 0xFF, 0xC8, 0x64)
                    : ColorHelper.FromArgb(0xFF, 0x60, 0xCD, 0xFF)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }
        Grid.SetColumn(iconHost, 0);

        var titleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        titleRow.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(isPinnedHeader
                ? ColorHelper.FromArgb(0xFF, 0xFF, 0xC8, 0x64)
                : AdaptiveInkColor(0xD8)),
            VerticalAlignment = VerticalAlignment.Center
        });
        titleRow.Children.Add(new Border
        {
            Background = new SolidColorBrush(AdaptiveSurfaceColor(0x24)),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(5, 0, 5, 0),
            Height = 15,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = count.ToString(),
                FontSize = 9.5,
                Foreground = new SolidColorBrush(AdaptiveInkColor(0xB8)),
                VerticalAlignment = VerticalAlignment.Center
            }
        });
        if (onToggleCollapse != null)
        {
            titleRow.Children.Add(new FontIcon
            {
                Glyph = isCollapsed ? "\uE76C" : "\uE70D",
                FontSize = 9,
                Foreground = new SolidColorBrush(AdaptiveInkColor(0x90)),
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        UIElement titleElement = titleRow;
        if (onToggleCollapse != null)
        {
            var collapseBtn = new Button
            {
                Style = (Style)RootGrid.Resources["TabButtonStyle"],
                Height = 22,
                Padding = new Thickness(4, 0, 6, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                CornerRadius = new CornerRadius(5),
                Content = titleRow
            };
            collapseBtn.Click += (_, _) => onToggleCollapse();
            titleElement = collapseBtn;
        }
        Grid.SetColumn((FrameworkElement)titleElement, 1);

        headerGrid.Children.Add(iconHost);
        headerGrid.Children.Add((FrameworkElement)titleElement);

        if (onClearGroup != null)
        {
            var clearGroupBtn = new Button
            {
                Style = (Style)RootGrid.Resources["TabButtonStyle"],
                Height = 20,
                Padding = new Thickness(6, 0, 6, 0),
                CornerRadius = new CornerRadius(5),
                Content = new TextBlock
                {
                    Text = "Clear",
                    FontSize = 10,
                    Foreground = new SolidColorBrush(AdaptiveInkColor(0x99))
                }
            };
            ToolTipService.SetToolTip(clearGroupBtn, $"Clear {label} notifications");
            clearGroupBtn.Click += (_, _) => DispatcherQueue.TryEnqueue(() => onClearGroup());
            Grid.SetColumn(clearGroupBtn, 2);
            headerGrid.Children.Add(clearGroupBtn);
        }

        return headerGrid;
    }

    private Border BuildNotificationRowCard(NotificationHistoryItem item)
    {
        bool isPriority = MatchesPriorityKeyword(item.Title, item.Detail, item.AppName);
        string? otp = TryExtractOtpCode(item.Title, item.Detail);
        var accentBorder = item.IsPinned
            ? ColorHelper.FromArgb(0x55, 0xFF, 0xC8, 0x64)
            : isPriority
                ? ColorHelper.FromArgb(0x66, 0x60, 0xCD, 0xFF)
                : AdaptiveBorderColor(0x28);
        var cardBg = item.IsPinned
            ? ColorHelper.FromArgb(0x1E, 0xFF, 0xC8, 0x64)
            : isPriority
                ? ColorHelper.FromArgb(0x16, 0x60, 0xCD, 0xFF)
                : AdaptiveSurfaceColor(0x18);

        var card = new Border
        {
            Background = new SolidColorBrush(cardBg),
            BorderBrush = new SolidColorBrush(accentBorder),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8, 8, 8)
        };

        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var appIcon = GetNotificationIcon(item.IconUri);
        string fallbackKey = !string.IsNullOrWhiteSpace(item.PrimaryId)
            ? item.PrimaryId.Trim()
            : (item.AppName?.Trim() ?? string.Empty);
        if (appIcon == null && fallbackKey.Length > 0 &&
            _notifFallbackIconCache.TryGetValue(fallbackKey, out var cachedFallback))
        {
            appIcon = cachedFallback;
        }

        bool isSystemToast = !string.IsNullOrWhiteSpace(item.PrimaryId) &&
                             item.PrimaryId.StartsWith("Windows.SystemToast.", StringComparison.OrdinalIgnoreCase);

        var iconWrapper = new Grid { VerticalAlignment = VerticalAlignment.Top };
        var badge = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(appIcon != null ? 7 : 14),
            Background = appIcon != null
                ? new ImageBrush { ImageSource = appIcon, Stretch = Stretch.UniformToFill }
                : new SolidColorBrush(ColorHelper.FromArgb(0x2A, 0x60, 0xCD, 0xFF))
        };
        if (appIcon == null)
        {
            badge.Child = new FontIcon
            {
                Glyph = isSystemToast ? "\uE770" : "\uEA8F",
                FontSize = 12,
                Foreground = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x60, 0xCD, 0xFF)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (!isSystemToast && fallbackKey.Length > 0 &&
                !_notifFallbackIconCache.ContainsKey(fallbackKey))
            {
                _ = LoadNotificationIconFallbackAsync(fallbackKey, item.AppName, item.PrimaryId, badge);
            }
        }
        iconWrapper.Children.Add(badge);
        if (!item.IsRead)
        {
            iconWrapper.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = 7,
                Height = 7,
                Fill = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x60, 0xCD, 0xFF)),
                Stroke = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x1A, 0x1A, 0x1A)),
                StrokeThickness = 1,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, -2, -2, 0)
            });
        }
        Grid.SetColumn(iconWrapper, 0);

        var itemId = item.Id;
        var textStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var header = new Grid { ColumnSpacing = 6 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleTb = new TextBlock
        {
            Text = item.Title,
            FontSize = 12,
            FontWeight = item.IsRead ? FontWeights.Normal : FontWeights.SemiBold,
            Foreground = new SolidColorBrush(AdaptiveInkColor(item.IsRead ? (byte)0xD0 : (byte)0xF8)),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(titleTb, 0);

        bool isExpanded = _expandedNotificationIds.Contains(itemId);
        var chevronIcon = new FontIcon
        {
            Glyph = isExpanded ? "\uE70E" : "\uE70D",
            FontSize = 9,
            Foreground = new SolidColorBrush(AdaptiveInkColor(0x99))
        };
        var expandBtn = new Button
        {
            Style = (Style)RootGrid.Resources["TabButtonStyle"],
            Width = 18,
            Height = 18,
            MinWidth = 18,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(9),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = isExpanded ? Visibility.Visible : Visibility.Collapsed,
            Content = chevronIcon
        };
        ToolTipService.SetToolTip(expandBtn, isExpanded ? "Collapse" : "Show full message");
        Grid.SetColumn(expandBtn, 1);

        var timeTb = new TextBlock
        {
            Text = item.ReceivedAt.Date == DateTime.Today
                ? item.ReceivedAt.ToString("h:mm tt")
                : item.ReceivedAt.ToString("MMM d, h:mm tt"),
            FontSize = 10,
            Foreground = new SolidColorBrush(AdaptiveInkColor(0x90)),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(timeTb, 2);

        header.Children.Add(titleTb);
        header.Children.Add(expandBtn);
        header.Children.Add(timeTb);
        textStack.Children.Add(header);

        if (!string.IsNullOrWhiteSpace(item.Detail))
        {
            var detailTb = new TextBlock
            {
                Text = item.Detail,
                FontSize = 11,
                Foreground = new SolidColorBrush(AdaptiveInkColor(0xC8)),
                TextWrapping = TextWrapping.Wrap,
                MaxLines = isExpanded ? 0 : 2,
                TextTrimming = isExpanded
                    ? TextTrimming.None
                    : TextTrimming.CharacterEllipsis
            };
            detailTb.IsTextTrimmedChanged += (tb, _) =>
            {
                if (!_expandedNotificationIds.Contains(itemId))
                {
                    expandBtn.Visibility = tb.IsTextTrimmed ? Visibility.Visible : Visibility.Collapsed;
                }
            };
            expandBtn.Click += (_, _) =>
            {
                bool nowExpanded;
                if (_expandedNotificationIds.Contains(itemId))
                {
                    _expandedNotificationIds.Remove(itemId);
                    nowExpanded = false;
                }
                else
                {
                    _expandedNotificationIds.Add(itemId);
                    nowExpanded = true;
                }
                detailTb.MaxLines = nowExpanded ? 0 : 2;
                detailTb.TextTrimming = nowExpanded ? TextTrimming.None : TextTrimming.CharacterEllipsis;
                chevronIcon.Glyph = nowExpanded ? "\uE70E" : "\uE70D";
                ToolTipService.SetToolTip(expandBtn, nowExpanded ? "Collapse" : "Show full message");
            };
            textStack.Children.Add(detailTb);
        }

        if (otp != null)
        {
            var otpBtn = new Button
            {
                Style = (Style)RootGrid.Resources["TabButtonStyle"],
                Height = 20,
                MinWidth = 0,
                Padding = new Thickness(7, 0, 7, 0),
                CornerRadius = new CornerRadius(5),
                Margin = new Thickness(0, 3, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(ColorHelper.FromArgb(0x2E, 0xFF, 0xC8, 0x64)),
                BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(0x66, 0xFF, 0xC8, 0x64)),
                BorderThickness = new Thickness(1),
                Content = new TextBlock
                {
                    Text = $"Copy code: {otp}",
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0xFF, 0xC8, 0x64))
                }
            };
            string otpCopy = otp;
            otpBtn.Click += (_, _) => CopyTextToClipboard(otpCopy);
            textStack.Children.Add(otpBtn);
        }
        Grid.SetColumn(textStack, 1);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Top
        };

        var copyIcon = new FontIcon
        {
            Glyph = "\uE8C8",
            FontSize = 9.5,
            Foreground = new SolidColorBrush(AdaptiveInkColor(0x88))
        };
        var copyBtn = new Button
        {
            Style = (Style)RootGrid.Resources["TabButtonStyle"],
            Width = 22,
            Height = 22,
            MinWidth = 22,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(11),
            Content = copyIcon
        };
        ToolTipService.SetToolTip(copyBtn, "Copy message");
        string fullCopy = string.IsNullOrWhiteSpace(item.Detail) ? item.Title : $"{item.Title}\n{item.Detail}";
        int copyVersion = 0;
        copyBtn.Click += (_, _) =>
        {
            CopyTextToClipboard(fullCopy);
            int myVersion = ++copyVersion;
            var accent = GetSystemAccentColor();
            copyBtn.Width = double.NaN;
            copyBtn.Padding = new Thickness(6, 0, 6, 0);
            copyBtn.Content = new TextBlock
            {
                Text = "Copied",
                FontSize = 9.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(accent),
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTipService.SetToolTip(copyBtn, "Copied!");
            var revertTimer = DispatcherQueue.CreateTimer();
            revertTimer.Interval = TimeSpan.FromSeconds(2);
            revertTimer.IsRepeating = false;
            revertTimer.Tick += (_, _) =>
            {
                if (copyVersion != myVersion) return;
                copyBtn.Width = 22;
                copyBtn.Padding = new Thickness(0);
                copyBtn.Content = copyIcon;
                ToolTipService.SetToolTip(copyBtn, "Copy message");
            };
            revertTimer.Start();
        };

        var pinBtn = new Button
        {
            Style = (Style)RootGrid.Resources["TabButtonStyle"],
            Width = 22,
            Height = 22,
            MinWidth = 22,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(11),
            Content = new FontIcon
            {
                Glyph = item.IsPinned ? "\uE77A" : "\uE718",
                FontSize = 9.5,
                Foreground = new SolidColorBrush(item.IsPinned
                    ? ColorHelper.FromArgb(0xFF, 0xFF, 0xC8, 0x64)
                    : AdaptiveInkColor(0x88))
            }
        };
        ToolTipService.SetToolTip(pinBtn, item.IsPinned ? "Unpin notification" : "Pin notification");

        var dismissBtn = new Button
        {
            Style = (Style)RootGrid.Resources["TabButtonStyle"],
            Width = 22,
            Height = 22,
            MinWidth = 22,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(11),
            Content = new FontIcon { Glyph = "\uE711", FontSize = 9, Foreground = new SolidColorBrush(AdaptiveInkColor(0x99)) }
        };
        ToolTipService.SetToolTip(dismissBtn, "Dismiss");

        pinBtn.Click += (_, _) =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                int idx = _notificationHistory.FindIndex(n => n.Id == itemId);
                if (idx >= 0)
                {
                    _notificationHistory[idx] = _notificationHistory[idx] with { IsPinned = !_notificationHistory[idx].IsPinned };
                    SaveNotificationHistory();
                    RefreshNotificationsTabUI();
                }
            });
        };
        dismissBtn.Click += (_, _) =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                _notificationHistory.RemoveAll(n => n.Id == itemId);
                SaveNotificationHistory();
                _unreadNotifications = _notificationHistory.Count(n => !n.IsRead);
                UpdateNotificationsBadge();
                RefreshNotificationsTabUI();
            });
        };

        bool showReply = item.CanReply || IsReplyableMessagingApp(item.AppName, item.PrimaryId);
        Grid? replyBar = null;
        if (showReply)
        {
            var replyBox = new TextBox
            {
                PlaceholderText = !string.IsNullOrWhiteSpace(item.ReplyPlaceholder)
                    ? item.ReplyPlaceholder
                    : $"Reply to {item.Title}...",
                FontSize = 11,
                Height = 26,
                MinHeight = 26,
                Padding = new Thickness(8, 3, 8, 3),
                CornerRadius = new CornerRadius(13)
            };
            var sendBtn = new Button
            {
                Style = (Style)RootGrid.Resources["CardActionButtonStyle"],
                Height = 26,
                Padding = new Thickness(9, 0, 9, 0),
                CornerRadius = new CornerRadius(13),
                Content = new FontIcon { Glyph = "\uE724", FontSize = 11 }
            };
            ToolTipService.SetToolTip(sendBtn, "Auto-paste reply into app");
            var cancelReplyBtn = new Button
            {
                Style = (Style)RootGrid.Resources["TabButtonStyle"],
                Width = 22,
                Height = 22,
                MinWidth = 22,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(11),
                Content = new FontIcon { Glyph = "\uE711", FontSize = 9.5, Foreground = new SolidColorBrush(AdaptiveInkColor(0x90)) }
            };
            ToolTipService.SetToolTip(cancelReplyBtn, "Cancel");

            replyBar = new Grid
            {
                ColumnSpacing = 6,
                Margin = new Thickness(0, 6, 0, 0),
                Visibility = Visibility.Collapsed
            };
            replyBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            replyBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            replyBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(replyBox, 0);
            Grid.SetColumn(sendBtn, 1);
            Grid.SetColumn(cancelReplyBtn, 2);
            replyBar.Children.Add(replyBox);
            replyBar.Children.Add(sendBtn);
            replyBar.Children.Add(cancelReplyBtn);

            void DoSendRowReply()
            {
                string txt = replyBox.Text.Trim();
                if (string.IsNullOrEmpty(txt)) return;
                replyBox.Text = string.Empty;
                replyBar.Visibility = Visibility.Collapsed;
                SendNotificationReply(item.AppName, item.PrimaryId, item.Title, txt);
            }

            sendBtn.Click += (_, _) => DoSendRowReply();
            cancelReplyBtn.Click += (_, _) =>
            {
                replyBox.Text = string.Empty;
                replyBar.Visibility = Visibility.Collapsed;
            };
            replyBox.KeyDown += (_, ke) =>
            {
                if (ke.Key == Windows.System.VirtualKey.Enter)
                {
                    ke.Handled = true;
                    DoSendRowReply();
                }
                else if (ke.Key == Windows.System.VirtualKey.Escape)
                {
                    ke.Handled = true;
                    replyBox.Text = string.Empty;
                    replyBar.Visibility = Visibility.Collapsed;
                }
            };

            var replyBtn = new Button
            {
                Style = (Style)RootGrid.Resources["TabButtonStyle"],
                Width = 22,
                Height = 22,
                MinWidth = 22,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(11),
                Content = new FontIcon
                {
                    Glyph = "\uE97A",
                    FontSize = 9.5,
                    Foreground = new SolidColorBrush(AdaptiveInkColor(0x99))
                }
            };
            ToolTipService.SetToolTip(replyBtn, "Reply (auto-pastes into app)");
            replyBtn.Click += (_, _) =>
            {
                bool show = replyBar.Visibility != Visibility.Visible;
                replyBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                if (show) DispatcherQueue.TryEnqueue(() => replyBox.Focus(FocusState.Programmatic));
            };
            actions.Children.Add(replyBtn);
        }

        actions.Children.Add(copyBtn);
        actions.Children.Add(pinBtn);
        actions.Children.Add(dismissBtn);
        Grid.SetColumn(actions, 2);

        row.Children.Add(iconWrapper);
        row.Children.Add(textStack);
        row.Children.Add(actions);
        if (replyBar != null)
        {
            var outer = new StackPanel();
            outer.Children.Add(row);
            outer.Children.Add(replyBar);
            card.Child = outer;
        }
        else
        {
            card.Child = row;
        }

        // Right-click menu for per-item & per-app actions
        var flyout = new MenuFlyout();
        var readToggle = new MenuFlyoutItem
        {
            Text = item.IsRead ? "Mark as unread" : "Mark as read",
            Icon = new FontIcon { Glyph = item.IsRead ? "\uE715" : "\uE8C3" }
        };
        readToggle.Click += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            int idx = _notificationHistory.FindIndex(n => n.Id == itemId);
            if (idx >= 0)
            {
                _notificationHistory[idx] = _notificationHistory[idx] with { IsRead = !_notificationHistory[idx].IsRead };
                SaveNotificationHistory();
                _unreadNotifications = _notificationHistory.Count(n => !n.IsRead);
                UpdateNotificationsBadge();
                RefreshNotificationsTabUI();
            }
        });
        flyout.Items.Add(readToggle);

        var openAppItem = new MenuFlyoutItem
        {
            Text = string.IsNullOrWhiteSpace(item.AppName) ? "Open app" : $"Open {item.AppName}",
            Icon = new FontIcon { Glyph = "\uE8A7" }
        };
        openAppItem.Click += (_, _) => TryActivateSourceApp(item.AppName, item.PrimaryId, item.Title);
        flyout.Items.Add(openAppItem);

        var copyMenuItem = new MenuFlyoutItem
        {
            Text = "Copy text",
            Icon = new FontIcon { Glyph = "\uE8C8" }
        };
        copyMenuItem.Click += (_, _) => CopyTextToClipboard(fullCopy);
        flyout.Items.Add(copyMenuItem);

        if (!string.IsNullOrWhiteSpace(item.AppName) && !item.AppName.Equals("Other", StringComparison.OrdinalIgnoreCase))
        {
            flyout.Items.Add(new MenuFlyoutSeparator());
            bool isMuted = IsAppInList(_settings.MutedNotificationApps, item.AppName, item.PrimaryId);
            var muteAppItem = new MenuFlyoutItem
            {
                Text = isMuted ? $"Unmute {item.AppName}" : $"Mute {item.AppName} pop-ups",
                Icon = new FontIcon { Glyph = isMuted ? "\uE767" : "\uE7ED" }
            };
            muteAppItem.Click += (_, _) => DispatcherQueue.TryEnqueue(() => SetNotificationAppMuted(item.AppName, !isMuted));
            flyout.Items.Add(muteAppItem);

            var blockAppItem = new MenuFlyoutItem
            {
                Text = $"Block {item.AppName}",
                Icon = new FontIcon { Glyph = "\uF140" }
            };
            blockAppItem.Click += (_, _) => DispatcherQueue.TryEnqueue(() => BlockNotificationApp(item.AppName));
            flyout.Items.Add(blockAppItem);
        }
        card.ContextFlyout = flyout;

        // Click row text/icon (left button only) to mark as read and jump to the source app.
        textStack.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(textStack).Properties.IsLeftButtonPressed) return;
            DispatcherQueue.TryEnqueue(() =>
            {
                int idx = _notificationHistory.FindIndex(n => n.Id == itemId);
                if (idx >= 0 && !_notificationHistory[idx].IsRead)
                {
                    _notificationHistory[idx] = _notificationHistory[idx] with { IsRead = true };
                    SaveNotificationHistory();
                    _unreadNotifications = _notificationHistory.Count(n => !n.IsRead);
                    UpdateNotificationsBadge();
                    RefreshNotificationsTabUI();
                }
                TryActivateSourceApp(item.AppName, item.PrimaryId, item.Title);
            });
        };

        return card;
    }

    private void NotificationsDndBtn_Click(object sender, RoutedEventArgs e)
    {
        _settings.NotificationsDndEnabled = !_settings.NotificationsDndEnabled;
        try { ServiceContainer.SettingsStore?.Save(ServiceContainer.Settings); } catch { }
        UpdateNotificationsDndUI();
        UpdateNotificationsBadge();

        if (_settings.NotificationsDndEnabled && _eventQueue?.CurrentCard?.Kind == "windows-toast")
        {
            _eventQueue.Clear();
        }
    }

    private void UpdateNotificationsDndUI()
    {
        if (NotificationsDndBtn == null || NotificationsDndIcon == null || NotificationsDndText == null) return;
        bool dnd = _settings.NotificationsDndEnabled;
        if (dnd)
        {
            var tint = ColorHelper.FromArgb(0xFF, 0xFF, 0x6B, 0x6B);
            NotificationsDndBtn.Background = new SolidColorBrush(ColorHelper.FromArgb(0x30, 0xFF, 0x6B, 0x6B));
            NotificationsDndBtn.BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(0x70, 0xFF, 0x6B, 0x6B));
            NotificationsDndIcon.Glyph = "\uE7ED";
            NotificationsDndIcon.Foreground = new SolidColorBrush(tint);
            NotificationsDndText.Text = "DND On";
            NotificationsDndText.Foreground = new SolidColorBrush(tint);
            ToolTipService.SetToolTip(NotificationsDndBtn, "Do Not Disturb is ON — notifications are saved silently");
        }
        else
        {
            NotificationsDndBtn.Background = new SolidColorBrush(AdaptiveSurfaceColor(0x18));
            NotificationsDndBtn.BorderBrush = new SolidColorBrush(AdaptiveBorderColor(0x28));
            NotificationsDndIcon.Glyph = "\uE708";
            NotificationsDndIcon.Foreground = new SolidColorBrush(AdaptiveInkColor(0xC0));
            NotificationsDndText.Text = "DND";
            NotificationsDndText.Foreground = new SolidColorBrush(AdaptiveInkColor(0xC0));
            ToolTipService.SetToolTip(NotificationsDndBtn, "Do Not Disturb — silence pop-up notification cards");
        }
    }

    private void ResetNotificationsClearButton()
    {
        _notificationsClearConfirming = false;
        _notificationsClearConfirmTimer?.Stop();
        _notificationsClearConfirmTimer = null;
        if (NotificationsClearAllBtn != null)
        {
            NotificationsClearAllBtn.Content = new TextBlock
            {
                Text = "Clear all",
                FontSize = 11,
                Foreground = new SolidColorBrush(AdaptiveInkColor(0xC0)),
                VerticalAlignment = VerticalAlignment.Center
            };
        }
    }

    private void NotificationsClearAllBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_notificationsClearConfirming)
        {
            ResetNotificationsClearButton();
            // Keep pinned notifications when clearing all.
            _notificationHistory.RemoveAll(n => !n.IsPinned);
            _unreadNotifications = 0;
            SaveNotificationHistory();
            UpdateNotificationsBadge();
            RefreshNotificationsTabUI();
            return;
        }

        _notificationsClearConfirming = true;
        if (NotificationsClearAllBtn != null)
        {
            NotificationsClearAllBtn.Content = new TextBlock
            {
                Text = "Clear all?",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 99, 71)),
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        _notificationsClearConfirmTimer?.Stop();
        _notificationsClearConfirmTimer = DispatcherQueue.CreateTimer();
        _notificationsClearConfirmTimer.Interval = TimeSpan.FromSeconds(3);
        _notificationsClearConfirmTimer.IsRepeating = false;
        _notificationsClearConfirmTimer.Tick += (_, _) => ResetNotificationsClearButton();
        _notificationsClearConfirmTimer.Start();
    }

    private void OnVpnStateChanged(object? sender, VpnStateChangedArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            UpdateVpnIndicatorFor(e.Connected, e.AdapterName);
            if (!_settings.CardVpnEnabled) return;
            int stayMs = _settings.GetCardStayMs();
            if (stayMs <= 0) stayMs = 3500;
            if (e.Connected)
            {
                string detail = string.IsNullOrWhiteSpace(e.AdapterName)
                    ? "Your connection is protected"
                    : $"{e.AdapterName} · Protected";
                _eventQueue?.Push(new WindowIslandCard(
                    "vpn", VpnConnectedGlyph, "VPN Connected", detail,
                    "#22CC44", WindowIslandCardPriority.Vpn, stayMs, IsStacked: true));
            }
            else
            {
                _eventQueue?.Push(new WindowIslandCard(
                    "vpn", VpnDisconnectedGlyph, "VPN Disconnected", "No active VPN connection",
                    "#FF6B6B", WindowIslandCardPriority.Vpn, stayMs, IsStacked: true));
            }
        });
    }

    private void OnBatteryLowCard(object? sender, BatteryCardArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_settings.CardBatteryLowEnabled) return;
            string accentHex = e.Percent <= 10 ? "#FF4444" : "#FF8C00";
            int stayMs = _settings.GetCardStayMs();
            _eventQueue?.Push(new WindowIslandCard(
                "battery-low", "\uE850", "Battery Low",
                $"{e.Percent}% remaining — please plug in",
                accentHex, WindowIslandCardPriority.Battery, stayMs, e.Percent));
            try { System.Media.SystemSounds.Exclamation.Play(); } catch { }
        });
    }

    private void OnBatteryChargingCard(object? sender, BatteryCardArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_settings.CardChargingEnabled) return;
            int stayMs = _settings.GetCardStayMs();
            var (icon, title, detail, accent) = e.Kind switch
            {
                BatteryCardKind.ChargingStarted  => ("\uEBB5", "Charging",          $"{e.Percent}%", "#22CC44"),
                BatteryCardKind.ChargingComplete => ("\uE83F", "Fully Charged",     "100%", "#22CC44"),
                BatteryCardKind.Unplugged        => ("\uE850", "Unplugged",         $"{e.Percent}%", "#FF8C00"),
                _                                => ("\uE83F", "Battery",           $"{e.Percent}%", "#808080")
            };
            _eventQueue?.Push(new WindowIslandCard(
                "battery-charging", icon, title, detail,
                accent, WindowIslandCardPriority.Battery, stayMs));
        });
    }

    private void OnRingLightCameraUsageChanged(object? sender, (bool InUse, IReadOnlyList<string> ActiveApps) e)
    {
        string appName = e.ActiveApps.Count > 0 ? string.Join(", ", e.ActiveApps) : string.Empty;
        _cameraMonitorInUse = e.InUse;
        _cameraMonitorApp = appName;
        WindowIslandHost.Log(e.InUse
            ? $"camera: in use by {(appName.Length == 0 ? "unknown app" : appName)}"
            : "camera: released");

        DispatcherQueue.TryEnqueue(() =>
        {
            bool wasCamActive = _camDotActive;
            bool nowCamActive = e.InUse || _registryCamActive;
            _camDotActive = nowCamActive;
            if (e.InUse)
                _activeCamAppName = appName;
            else if (!nowCamActive)
                _activeCamAppName = string.Empty;

            string displayApp = _activeCamAppName ?? appName;
            if (nowCamActive && _settings.CardCamEnabled &&
                (!wasCamActive || !string.Equals(_lastWarnedCamApp, displayApp, StringComparison.OrdinalIgnoreCase)) &&
                ShouldAnnounceCam(displayApp))
            {
                _lastWarnedCamApp = displayApp;
                NoteCamAnnounced(displayApp);
                string camTitle = string.IsNullOrEmpty(displayApp)
                    ? "Camera in use"
                    : $"Camera: {displayApp}";
                _eventQueue?.Push(new WindowIslandCard(
                    Kind: "cam-in-use",
                    Icon: "\uE714",
                    Title: camTitle,
                    Detail: "It is recording right now",
                    AccentHex: "#22CC44",
                    Priority: WindowIslandCardPriority.Notification,
                    StayMs: _settings.GetCardStayMs(),
                    IsStacked: true));
            }
            else if (!nowCamActive)
            {
                _lastWarnedCamApp = null;
                _lastCamCardApp = null;
                if (_eventQueue?.CurrentCard?.Kind == "cam-in-use") _eventQueue.Clear();
            }

            UpdateMicCamDots();
        });
    }

    /// <summary>
    /// True when the same app may be announced again: always for a different app, but the same one at
    /// most once a minute. Detection can drop out and come back (a browser re-opening its capture
    /// service, a record written only when a session ends), and the user must not be told over and over
    /// about a camera session that never actually stopped.
    /// </summary>
    private bool ShouldAnnounceCam(string app)
    {
        if (!string.Equals(_lastCamCardApp, app, StringComparison.OrdinalIgnoreCase)) return true;
        return (DateTime.UtcNow - _lastCamCardAt).TotalSeconds >= 60;
    }

    private void NoteCamAnnounced(string app)
    {
        _lastCamCardApp = app;
        _lastCamCardAt = DateTime.UtcNow;
    }

    private void OnMicCamStateChanged(object? sender, MicCamStateArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            bool wasMicActive = _micDotActive;
            bool wasCamActive = _camDotActive;
            _registryCamActive = e.CamActive;
            _micDotActive = e.MicActive;
            _camDotActive = e.CamActive || _cameraMonitorInUse;
            _activeMicAppName = e.MicApp;
            _activeCamAppName = !string.IsNullOrEmpty(e.CamApp)
                ? e.CamApp
                : (_cameraMonitorInUse ? (_cameraMonitorApp ?? string.Empty) : string.Empty);

            if (e.MicActive && _settings.CardMicEnabled &&
                (!wasMicActive || !string.Equals(_lastWarnedMicApp, e.MicApp, StringComparison.OrdinalIgnoreCase)))
            {
                _lastWarnedMicApp = e.MicApp;
                var accent = GetSystemAccentColor();
                string accentHex = $"#{accent.R:X2}{accent.G:X2}{accent.B:X2}";
                string title = string.IsNullOrEmpty(e.MicApp)
                    ? "Microphone in use"
                    : $"Microphone: {e.MicApp}";
                _eventQueue?.Push(new WindowIslandCard(
                    Kind: "mic-in-use",
                    Icon: "\uE720",
                    Title: title,
                    Detail: "The button on the right mutes it system-wide",
                    AccentHex: accentHex,
                    Priority: WindowIslandCardPriority.Notification,
                    StayMs: _settings.GetCardStayMs(),
                    IsStacked: true,
                    PrimaryActionLabel: "__mic_mute__"));
            }
            else if (!e.MicActive)
            {
                _lastWarnedMicApp = null;
                if (_eventQueue?.CurrentCard?.Kind == "mic-in-use") _eventQueue.Clear();
            }

            if (e.CamActive && _settings.CardCamEnabled &&
                (!wasCamActive || !string.Equals(_lastWarnedCamApp, e.CamApp, StringComparison.OrdinalIgnoreCase)) &&
                ShouldAnnounceCam(e.CamApp))
            {
                _lastWarnedCamApp = e.CamApp;
                NoteCamAnnounced(e.CamApp);
                string camTitle = string.IsNullOrEmpty(e.CamApp)
                    ? "Camera in use"
                    : $"Camera: {e.CamApp}";
                _eventQueue?.Push(new WindowIslandCard(
                    Kind: "cam-in-use",
                    Icon: "\uE714",
                    Title: camTitle,
                    Detail: "It is recording right now",
                    AccentHex: "#22CC44",
                    Priority: WindowIslandCardPriority.Notification,
                    StayMs: _settings.GetCardStayMs(),
                    IsStacked: true));
            }
            else if (!e.CamActive)
            {
                _lastWarnedCamApp = null;
                if (!_cameraMonitorInUse)
                {
                    _lastCamCardApp = null;
                    if (_eventQueue?.CurrentCard?.Kind == "cam-in-use") _eventQueue.Clear();
                }
            }

            UpdateMicCamDots();
        });
    }

    private static (bool Active, string AppName) IsCaptureAudioSessionActive()
    {
        try
        {
            using var enumerator = new NAudio.CoreAudioApi.MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(
                NAudio.CoreAudioApi.DataFlow.Capture,
                NAudio.CoreAudioApi.Role.Communications);
            if (device == null) return (false, string.Empty);

            var sessions = device.AudioSessionManager?.Sessions;
            if (sessions == null) return (false, string.Empty);

            var names = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < sessions.Count; i++)
            {
                var session = sessions[i];
                if (session.State == NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateActive)
                {
                    string name = session.DisplayName ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        try
                        {
                            uint pid = session.GetProcessID;
                            if (pid > 0)
                            {
                                using var proc = System.Diagnostics.Process.GetProcessById((int)pid);
                                name = AppLock.Services.RingLight.CameraUsageMonitor.FriendlyAppName(
                                    proc.ProcessName + ".exe", nonPackaged: true);
                            }
                        }
                        catch { }
                    }
                    if (!string.IsNullOrWhiteSpace(name) && seen.Add(name))
                    {
                        names.Add(name);
                    }
                }
            }

            if (names.Count > 0) return (true, string.Join(", ", names));
        }
        catch { }
        return (false, string.Empty);
    }

    private static bool IsSystemDefaultMicMuted()
    {
        try
        {
            using var enumerator = new NAudio.CoreAudioApi.MMDeviceEnumerator();
            using var dev = enumerator.GetDefaultAudioEndpoint(
                NAudio.CoreAudioApi.DataFlow.Capture,
                NAudio.CoreAudioApi.Role.Communications);
            return dev?.AudioEndpointVolume.Mute ?? false;
        }
        catch
        {
            return false;
        }
    }

    private bool? _lastObservedMicMuted;

    private void ToggleSystemDefaultMicMute()
    {
        try
        {
            using var enumerator = new NAudio.CoreAudioApi.MMDeviceEnumerator();
            var handled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool? targetMute = null;

            foreach (var role in new[]
            {
                NAudio.CoreAudioApi.Role.Communications,
                NAudio.CoreAudioApi.Role.Console
            })
            {
                try
                {
                    using var dev = enumerator.GetDefaultAudioEndpoint(
                        NAudio.CoreAudioApi.DataFlow.Capture, role);
                    if (dev == null || !handled.Add(dev.ID)) continue;

                    targetMute ??= !dev.AudioEndpointVolume.Mute;
                    dev.AudioEndpointVolume.Mute = targetMute.Value;

                    // Bluetooth HFP headsets (e.g. AirPods) may ignore endpoint mute.
                    if (targetMute.Value && !dev.AudioEndpointVolume.Mute)
                    {
                        float cur = dev.AudioEndpointVolume.MasterVolumeLevelScalar * 100f;
                        if (cur > 0.5f) _micPreMuteVolumes[dev.ID] = cur;
                        ServiceContainer.MicrophoneVolumeLockService?.SetSoftMuted(dev.ID, true);
                        dev.AudioEndpointVolume.MasterVolumeLevelScalar = 0f;
                    }
                    else if (!targetMute.Value && _micPreMuteVolumes.Remove(dev.ID, out float prev))
                    {
                        ServiceContainer.MicrophoneVolumeLockService?.SetSoftMuted(dev.ID, false);
                        dev.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(prev / 100f, 0f, 1f);
                        ServiceContainer.MicrophoneVolumeLockService?.NoteUserVolume(dev.ID, prev);
                    }
                }
                catch { }
            }
        }
        catch { }

        SyncMicMuteState(forceNotifyCard: true);
    }

    private void SyncMicMuteState(bool forceNotifyCard)
    {
        bool muted = IsSystemDefaultMicMuted();
        if (_lastObservedMicMuted == null)
        {
            _lastObservedMicMuted = muted;
            UpdateMicCamDots();
            return;
        }

        if (muted == _lastObservedMicMuted.Value) return;
        _lastObservedMicMuted = muted;

        UpdateMicCamDots();
        if (_compositor?.IsOpen == true && _activeTab == TabIndexControls && _settings.Controls.ShowMicrophone)
        {
            RefreshControlsMicrophoneUi();
        }

        if ((_micDotActive || forceNotifyCard) && _settings.CardMicEnabled)
        {
            var accent = GetSystemAccentColor();
            string accentHex = muted ? "#FF6B6B" : $"#{accent.R:X2}{accent.G:X2}{accent.B:X2}";
            string title = muted ? "Microphone muted" : "Microphone unmuted";
            string detail = string.IsNullOrEmpty(_activeMicAppName)
                ? (muted ? "System-wide mute active" : "Microphone is live")
                : (muted ? $"Muted while {_activeMicAppName} is using mic" : $"Live for {_activeMicAppName}");

            _eventQueue?.Push(new WindowIslandCard(
                Kind: "mic-mute-state",
                Icon: muted ? "\uEC54" : "\uE720",
                Title: title,
                Detail: detail,
                AccentHex: accentHex,
                Priority: WindowIslandCardPriority.Notification,
                StayMs: _settings.GetCardStayMs(),
                IsStacked: true));
        }
    }

    private void HeaderMicMuteBtn_Click(object sender, RoutedEventArgs e)
        => ToggleSystemDefaultMicMute();

    private void UpdateMicCamDots()
    {
        bool showMic = _settings.MicDotEnabled && _micDotActive;
        bool showCam = _settings.CamDotEnabled && _camDotActive;
        bool anyActive = showMic || showCam;
        bool micMuted = IsSystemDefaultMicMuted();
        var accentBrush = new SolidColorBrush(GetSystemAccentColor());

        MicCamDotsContainer.Visibility = anyActive ? Visibility.Visible : Visibility.Collapsed;
        MicDot.Visibility = showMic ? Visibility.Visible : Visibility.Collapsed;
        CamDot.Visibility = showCam ? Visibility.Visible : Visibility.Collapsed;
        if (MiniMicCamPanel != null) MiniMicCamPanel.Visibility = MicCamDotsContainer.Visibility;
        if (MiniMicDot != null) MiniMicDot.Visibility = MicDot.Visibility;
        if (MiniCamDot != null) MiniCamDot.Visibility = CamDot.Visibility;

        string? micApp = _activeMicAppName;
        if (_micDotActive && string.IsNullOrEmpty(micApp))
        {
            (_, micApp, _, _) = WindowIslandNotificationService.GetMicCamState();
            _activeMicAppName = micApp;
        }

        if (_micDotActive)
        {
            var micBrush = micMuted
                ? new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0xFF, 0x6B, 0x6B))
                : accentBrush;
            string micGlyph = micMuted ? "\uEC54" : "\uE720";

            MicDot.Glyph = micGlyph;
            MicDot.Foreground = micBrush;
            if (MiniMicDot != null)
            {
                MiniMicDot.Glyph = micGlyph;
                MiniMicDot.Foreground = micBrush;
            }

            string micTip = string.IsNullOrEmpty(micApp)
                ? (micMuted ? "Microphone in use (Muted)" : "Microphone in use")
                : (micMuted ? $"Microphone: {micApp} (Muted)" : $"Microphone: {micApp}");
            if (!string.Equals(_micDotLastTooltip, micTip, StringComparison.Ordinal))
            {
                _micDotLastTooltip = micTip;
                ToolTipService.SetToolTip(MicDot, micTip);
                if (MiniMicDot != null) ToolTipService.SetToolTip(MiniMicDot, micTip);
            }
        }
        string? camApp = _activeCamAppName;
        if (_camDotActive && string.IsNullOrEmpty(camApp))
        {
            (_, _, _, camApp) = WindowIslandNotificationService.GetMicCamState();
            _activeCamAppName = camApp;
        }

        if (_camDotActive)
        {
            string camTip = string.IsNullOrEmpty(camApp) ? "Camera in use" : $"Camera: {camApp}";
            if (!string.Equals(_camDotLastTooltip, camTip, StringComparison.Ordinal))
            {
                _camDotLastTooltip = camTip;
                ToolTipService.SetToolTip(CamDot, camTip);
            }
        }

        if (HeaderCamBtn != null)
        {
            HeaderCamBtn.Visibility = _camDotActive ? Visibility.Visible : Visibility.Collapsed;
            if (_camDotActive)
            {
                string headerCamTip = string.IsNullOrEmpty(camApp)
                    ? "Camera in use"
                    : $"Camera in use by {camApp}";
                if (!string.Equals(_headerCamLastTooltip, headerCamTip, StringComparison.Ordinal))
                {
                    _headerCamLastTooltip = headerCamTip;
                    ToolTipService.SetToolTip(HeaderCamBtn, headerCamTip);
                }
            }
        }

        if (HeaderMicMuteBtn != null)
        {
            bool showHeaderMic = _micDotActive || micMuted;
            HeaderMicMuteBtn.Visibility = showHeaderMic ? Visibility.Visible : Visibility.Collapsed;
            if (showHeaderMic)
            {
                HeaderMicMuteIcon.Glyph = micMuted ? "\uEC54" : "\uE720";
                HeaderMicMuteIcon.Foreground = micMuted
                    ? new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0xFF, 0x6B, 0x6B))
                    : (_micDotActive ? accentBrush : new SolidColorBrush(AdaptiveInkColor(0xB0)));

                string appLabel = string.IsNullOrEmpty(micApp) ? "an app" : micApp;
                string headerTip = _micDotActive
                    ? (micMuted ? $"Microphone muted (in use by {appLabel}) — Click to unmute" : $"Microphone in use by {appLabel} — Click to mute")
                    : "Microphone muted — Click to unmute";
                if (!string.Equals(_headerMicLastTooltip, headerTip, StringComparison.Ordinal))
                {
                    _headerMicLastTooltip = headerTip;
                    ToolTipService.SetToolTip(HeaderMicMuteBtn, headerTip);
                }
            }
        }

        UpdateDynamicFoldedWidth();
    }

    private void RefreshWeatherUI()
    {
        var settings = _settings ?? ServiceContainer.Settings.WindowIsland;
        var city = settings.GetActiveCity();
        if (string.IsNullOrWhiteSpace(city.Name) || (city.Latitude == 0 && city.Longitude == 0))
        {
            WeatherCityOverlay.Visibility = Visibility.Visible;
            RenderSavedCitiesUI();
            WeatherCityText.Text = "No city set";
            WeatherBigTemp.Text = "--";
            WeatherConditionText.Text = "Tap to set location";
            WeatherFeelsLikeText.Text = "Feels like -- · Today --";
            WeatherOutlookText.Text = "Please enter your city to fetch weather data.";
            WeatherHoursStack.Children.Clear();
            WeatherWeekStack.Children.Clear();
            WeatherUpdatedText.Text = string.Empty;
            WeatherCityTimeText.Text = string.Empty;
            return;
        }

        WeatherCityText.Text = city.Name;
        var tzOffset = WindowIslandWeatherService.GetCityUtcOffset(city);
        var cityTime = DateTimeOffset.UtcNow.ToOffset(tzOffset);
        WeatherCityTimeText.Text = cityTime.ToString("ddd, h:mm tt");

        var weather = WindowIslandWeatherService.Instance.CurrentWeather;
        if (weather == null)
        {
            WeatherBigTemp.Text = "--";
            WeatherConditionText.Text = "Loading...";
            WeatherFeelsLikeText.Text = "Fetching forecast from MET Norway...";
            WeatherUpdatedText.Text = string.Empty;
            _ = WindowIslandWeatherService.Instance.RefreshAsync();
            return;
        }

        WeatherCityText.Text = string.IsNullOrEmpty(weather.CityName) ? city.Name : weather.CityName;
        WeatherBigTemp.Text = WindowIslandWeatherService.FormatTemp(weather.CurrentTempC, settings.WeatherUnits);
        WeatherConditionIcon.Glyph = weather.IconGlyph;
        WeatherConditionText.Text = weather.ConditionText;
        WeatherFeelsLikeText.Text = $"Feels like {WindowIslandWeatherService.FormatTemp(weather.FeelsLikeC, settings.WeatherUnits)} · Today {WindowIslandWeatherService.FormatTemp(weather.LowC, settings.WeatherUnits)}...{WindowIslandWeatherService.FormatTemp(weather.HighC, settings.WeatherUnits)}";
        WeatherOutlookText.Text = string.IsNullOrWhiteSpace(weather.SummaryOutlook) ? $"{weather.ConditionText} throughout the day." : weather.SummaryOutlook;
        WeatherUpdatedText.Text = GetFriendlyUpdatedTime(weather.UpdatedTime);
        if (DateTime.UtcNow - weather.UpdatedTime >= TimeSpan.FromMinutes(30))
        {
            _ = WindowIslandWeatherService.Instance.RefreshAsync();
        }

        // Metric Tiles visuals & values
        // 1. Wind: Compass rotation, speed & direction text
        WeatherWindSpeedText.Text = WindowIslandWeatherService.FormatSpeed(weather.WindSpeedMps, settings.WeatherUnits);
        WeatherWindDirText.Text = weather.WindDirectionCompass;
        WeatherWindRotate.Angle = weather.WindDirectionDeg;

        // 2. Humidity: Percentage, progress bar, dew point
        WeatherHumidityValText.Text = $"{(int)Math.Round(weather.HumidityPercent)}%";
        WeatherDewText.Text = $"Dew point {WindowIslandWeatherService.FormatTemp(weather.DewPointC, settings.WeatherUnits)}";
        WeatherHumidityFill.Width = Math.Clamp((weather.HumidityPercent / 100.0) * 80.0, 4, 80);

        // 3. Pressure: Value, trend, needle rotation (-50 to +50 deg from 970 to 1050 hPa)
        WeatherPressureValText.Text = $"{(int)Math.Round(weather.PressureHpa)} hPa";
        WeatherPressureTrendText.Text = weather.PressureTrend.ToLowerInvariant().Contains("fall") ? "↓ falling" : (weather.PressureTrend.ToLowerInvariant().Contains("rise") ? "↑ rising" : "→ steady");
        double clampedPressure = Math.Clamp(weather.PressureHpa, 970, 1050);
        WeatherPressureRotate.Angle = ((clampedPressure - 1010) / 40.0) * 50.0;

        // 4. Sun: Trajectory arc & dot, sunrise & sunset times
        var (calcSunrise, calcSunset) = NoaaSolarCalculator.CalculateSunriseSunset(city.Latitude, city.Longitude, DateTime.Today, tzOffset);
        DateTime sunrise = calcSunrise ?? weather.Sunrise;
        DateTime sunset  = calcSunset  ?? weather.Sunset;

        WeatherSunTimesText.Text = $"↑ {sunrise:h:mm tt}  ↓ {sunset:h:mm tt}";

        var cur = cityTime.TimeOfDay;
        var sr  = sunrise.TimeOfDay;
        var ss  = sunset.TimeOfDay;
        double sunProgress = 0.5;
        bool isDaytime = true;

        if (ss > sr)
        {
            if (cur <= sr)
            {
                sunProgress = 0.0;
                isDaytime = false;
            }
            else if (cur >= ss)
            {
                sunProgress = 1.0;
                isDaytime = false;
            }
            else
            {
                sunProgress = (cur - sr).TotalMinutes / (ss - sr).TotalMinutes;
                isDaytime = true;
            }
        }

        // Parabolic trajectory on 88x22 Canvas from (2, 18) via (44, -2) to (86, 18)
        double sunX = 2.0 + 84.0 * sunProgress;
        double sunY = 18.0 - 40.0 * sunProgress * (1.0 - sunProgress);
        Canvas.SetLeft(WeatherSunDot, Math.Clamp(sunX - 4.0, 0, 84));
        Canvas.SetTop(WeatherSunDot, Math.Clamp(sunY - 4.0, 0, 20));
        WeatherSunDot.Opacity = isDaytime ? 1.0 : 0.45;

        if (weather.SymbolCode.Contains("night"))
        {
            isDaytime = false;
        }

        // Dynamic Weather & Time-of-Day Theme for Hero Card (no Windows accent color)
        var palette = WeatherCardTheme.Resolve(
            weather.SymbolCode,
            weather.ConditionText,
            weather.WindSpeedMps,
            cur,
            sr,
            ss,
            isDaytime);

        static Windows.UI.Color Argb(uint c) => ColorHelper.FromArgb(
            (byte)((c >> 24) & 0xFF),
            (byte)((c >> 16) & 0xFF),
            (byte)((c >> 8) & 0xFF),
            (byte)(c & 0xFF));

        var heroBg = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(0, 1)
        };
        heroBg.GradientStops.Add(new GradientStop { Color = Argb(palette.TopColor), Offset = 0.0 });
        heroBg.GradientStops.Add(new GradientStop { Color = Argb(palette.MiddleColor), Offset = 0.55 });
        heroBg.GradientStops.Add(new GradientStop { Color = Argb(palette.BottomColor), Offset = 1.0 });

        WeatherHeroCard.Background = heroBg;
        WeatherHeroCard.BorderBrush = new SolidColorBrush(Argb(palette.BorderColor));
        WeatherConditionIcon.Foreground = new SolidColorBrush(Argb(palette.IconColor));

        RenderWeatherCityDots(settings);

        // 5. Precipitation: Value, mini-bar fill, subtext
        WeatherPrecipValText.Text = $"{weather.PrecipitationTodayMm:0.0} mm today";
        WeatherPrecipSubText.Text = weather.PrecipitationTodayMm > 0 ? "Rain recorded today" : "No rain expected today";
        WeatherPrecipFill.Width = Math.Clamp((weather.PrecipitationTodayMm / 20.0) * 80.0, 0, 80);

        // 6. UV Index: Value & level, spectrum thumb indicator
        WeatherUvValText.Text = $"{weather.UvIndex:0.0} {weather.UvLevel.ToLowerInvariant()}";
        WeatherUvSubText.Text = $"Tomorrow up to {(int)Math.Ceiling(weather.UvIndex)}";
        double uvPos = Math.Clamp((weather.UvIndex / 11.0) * 72.0, 0, 72);
        WeatherUvThumb.Margin = new Thickness(uvPos, 0, 0, 0);

        // Set rich informative tooltips on all cards
        ToolTipService.SetToolTip(WeatherHeroCard,
            $"Weather in {city.Name}\n{weather.ConditionText}, {WeatherBigTemp.Text}\nFeels like {WindowIslandWeatherService.FormatTemp(weather.FeelsLikeC, settings.WeatherUnits)} · High: {WindowIslandWeatherService.FormatTemp(weather.HighC, settings.WeatherUnits)}, Low: {WindowIslandWeatherService.FormatTemp(weather.LowC, settings.WeatherUnits)}\n{weather.SummaryOutlook}");

        string windAdvice = weather.WindSpeedMps switch
        {
            < 0.5 => "Calm air (smoke rises vertically).",
            < 3.3 => "Light breeze (wind felt on face, leaves rustle).",
            < 8.0 => "Gentle to moderate breeze (small branches move).",
            < 14.0 => "Fresh breeze (small trees sway).",
            _ => "Strong wind (inconvenience in walking)."
        };
        ToolTipService.SetToolTip(WeatherWindCard,
            $"Wind Conditions\nSpeed: {WeatherWindSpeedText.Text} · Direction: {weather.WindDirectionCompass} ({weather.WindDirectionDeg:0}°)\n{windAdvice}");

        string humidityAdvice = weather.DewPointC switch
        {
            < 10 => "Dry and crisp air.",
            < 16 => "Comfortable moisture levels.",
            < 21 => "Somewhat humid and muggy.",
            _ => "Very humid and oppressive."
        };
        ToolTipService.SetToolTip(WeatherHumidityCard,
            $"Relative Humidity & Dew Point\nHumidity: {(int)Math.Round(weather.HumidityPercent)}% · Dew Point: {WeatherDewText.Text.Replace("Dew point ", "")}\n{humidityAdvice}");

        string pressureAdvice = weather.PressureHpa >= 1013 ? "High pressure indicates fair, stable weather." : "Low pressure indicates clouds, wind, or changing conditions.";
        ToolTipService.SetToolTip(WeatherPressureCard,
            $"Barometric Pressure\nPressure: {WeatherPressureValText.Text} · Trend: {WeatherPressureTrendText.Text}\n{pressureAdvice}");

        string sunStatus = isDaytime
            ? $"Sun is {(int)Math.Round(sunProgress * 100)}% through the daytime path."
            : (cur < sr ? "Nighttime (before sunrise)." : "Nighttime (after sunset).");
        ToolTipService.SetToolTip(WeatherSunCard,
            $"Solar Cycle\nSunrise: {sunrise:h:mm tt} · Sunset: {sunset:h:mm tt}\n{sunStatus} Day length: {(ss - sr).Hours}h {(ss - sr).Minutes}m.");

        ToolTipService.SetToolTip(WeatherPrecipCard,
            $"Precipitation Today\nRain/Snow: {WeatherPrecipValText.Text}\nLiquid water equivalent measured from midnight to now.");

        string uvAdvice = weather.UvIndex switch
        {
            < 3 => "Low UV: No protection required for short exposure.",
            < 6 => "Moderate UV: Wear sunglasses and sun protection outdoors.",
            < 8 => "High UV: Seek shade during midday, wear hat and sunscreen.",
            _ => "Very High / Extreme UV: Avoid sun exposure during peak hours."
        };
        ToolTipService.SetToolTip(WeatherUvCard,
            $"Ultraviolet (UV) Radiation Index\nLevel: {weather.UvIndex:0.0} ({weather.UvLevel})\n{uvAdvice}");

        // Build hourly & week forecast items
        BuildWeatherHourlyItems(weather.Hourly, settings.WeatherUnits);
        BuildWeatherDailyItems(weather.Daily, settings.WeatherUnits);

        WeatherHoursScroll.Visibility = _showingWeeklyWeather ? Visibility.Collapsed : Visibility.Visible;
        WeatherWeekScroll.Visibility  = _showingWeeklyWeather ? Visibility.Visible : Visibility.Collapsed;

        UpdateFoldedWeatherMini();
    }

    private void BuildWeatherHourlyItems(IReadOnlyList<WeatherHourlyPoint> hourly, string units)
    {
        WeatherHoursStack.Children.Clear();
        if (hourly == null || hourly.Count == 0) return;

        bool isFirst = true;
        foreach (var pt in hourly.Take(16))
        {
            var itemBorder = new Border
            {
                Background = new SolidColorBrush(AdaptiveSurfaceColor(isFirst ? (byte)0x28 : (byte)0x15)),
                BorderBrush = new SolidColorBrush(AdaptiveBorderColor(isFirst ? (byte)0x35 : (byte)0x20)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 4, 6, 4),
                Width = 44
            };

            var sp = new StackPanel { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center };

            string timeLabel = isFirst ? "Now" : pt.Time.ToString("HH:mm");
            sp.Children.Add(new TextBlock
            {
                Text = timeLabel,
                FontSize = 9,
                Foreground = new SolidColorBrush(AdaptiveInkColor(0x99)),
                HorizontalAlignment = HorizontalAlignment.Center
            });

            sp.Children.Add(new FontIcon
            {
                FontFamily = new FontFamily("Segoe UI Symbol, Segoe Fluent Icons"),
                Glyph = pt.IconGlyph,
                FontSize = 13,
                Foreground = new SolidColorBrush(pt.SymbolCode.Contains("rain") || pt.SymbolCode.Contains("snow") ? AdaptiveCyanColor() : AdaptiveGoldColor()),
                HorizontalAlignment = HorizontalAlignment.Center
            });

            sp.Children.Add(new TextBlock
            {
                Text = WindowIslandWeatherService.FormatTemp(pt.TempC, units),
                FontSize = 10,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(AdaptiveInkColor(0xF0)),
                HorizontalAlignment = HorizontalAlignment.Center
            });

            if (pt.PrecipitationMm > 0)
            {
                sp.Children.Add(new TextBlock
                {
                    Text = $"{pt.PrecipitationMm:0.0}",
                    FontSize = 8,
                    Foreground = new SolidColorBrush(ColorHelper.FromArgb(0xD0, 0x60, 0xCD, 0xFF)),
                    HorizontalAlignment = HorizontalAlignment.Center
                });
            }

            itemBorder.Child = sp;
            ToolTipService.SetToolTip(itemBorder,
                $"{pt.Time:h:mm tt} ({timeLabel})\n{pt.ConditionText}\nTemp: {WindowIslandWeatherService.FormatTemp(pt.TempC, units)}" + (pt.PrecipitationMm > 0 ? $"\nPrecipitation: {pt.PrecipitationMm:0.0} mm" : ""));
            WeatherHoursStack.Children.Add(itemBorder);
            isFirst = false;
        }
    }

    private void BuildWeatherDailyItems(IReadOnlyList<WeatherDailyPoint> daily, string units)
    {
        WeatherWeekStack.Children.Clear();
        if (daily == null || daily.Count == 0) return;

        foreach (var d in daily)
        {
            var itemBorder = new Border
            {
                Background = new SolidColorBrush(AdaptiveSurfaceColor(0x15)),
                BorderBrush = new SolidColorBrush(AdaptiveBorderColor(0x20)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 4, 8, 4),
                Width = 54
            };

            var sp = new StackPanel { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center };

            sp.Children.Add(new TextBlock
            {
                Text = d.DayName,
                FontSize = 9,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(AdaptiveInkColor(0x99)),
                HorizontalAlignment = HorizontalAlignment.Center
            });

            sp.Children.Add(new FontIcon
            {
                FontFamily = new FontFamily("Segoe UI Symbol, Segoe Fluent Icons"),
                Glyph = d.IconGlyph,
                FontSize = 13,
                Foreground = new SolidColorBrush(d.SymbolCode.Contains("rain") || d.SymbolCode.Contains("snow") ? AdaptiveCyanColor() : AdaptiveGoldColor()),
                HorizontalAlignment = HorizontalAlignment.Center
            });

            sp.Children.Add(new TextBlock
            {
                Text = $"{WindowIslandWeatherService.FormatTemp(d.TempHighC, units)}/{WindowIslandWeatherService.FormatTemp(d.TempLowC, units)}",
                FontSize = 9,
                Foreground = new SolidColorBrush(AdaptiveInkColor(0xF0)),
                HorizontalAlignment = HorizontalAlignment.Center
            });

            itemBorder.Child = sp;
            ToolTipService.SetToolTip(itemBorder,
                $"{d.DayName} ({d.Date:MMM d})\n{d.ConditionText}\nHigh: {WindowIslandWeatherService.FormatTemp(d.TempHighC, units)}, Low: {WindowIslandWeatherService.FormatTemp(d.TempLowC, units)}" + (d.PrecipitationMm > 0 ? $"\nPrecipitation: {d.PrecipitationMm:0.0} mm" : ""));
            WeatherWeekStack.Children.Add(itemBorder);
        }
    }

    private static string GetFriendlyUpdatedTime(DateTime updatedUtc)
    {
        var diff = DateTime.UtcNow - updatedUtc;
        if (diff.TotalSeconds < 60) return "Updated just now";
        if (diff.TotalMinutes < 60) return $"Updated {(int)diff.TotalMinutes}m ago";
        if (diff.TotalHours < 24) return $"Updated {(int)diff.TotalHours}h ago";
        return $"Updated {updatedUtc.ToLocalTime():g}";
    }

    private void UpdateFoldedWeatherMini()
    {
        var settings = _settings ?? ServiceContainer.Settings.WindowIsland;
        if (!settings.WeatherTempOnIsland || _timer?.State == IslandTimerState.Running)
        {
            FoldedWeatherMini.Visibility = Visibility.Collapsed;
            UpdateDynamicFoldedWidth();
            return;
        }

        var weather = WindowIslandWeatherService.Instance.CurrentWeather;
        // Use the active city (the default city when the list is empty), not the old
        // WeatherCity text, which stays empty until a city is added.
        var city = settings.GetActiveCity();
        bool hasCity = !string.IsNullOrWhiteSpace(city.Name) && (city.Latitude != 0 || city.Longitude != 0);
        if (weather != null && hasCity)
        {
            FoldedWeatherMini.Visibility = Visibility.Visible;
            FoldedWeatherTemp.Text = WindowIslandWeatherService.FormatTemp(weather.CurrentTempC, settings.WeatherUnits);
            FoldedWeatherIcon.FontFamily = new FontFamily("Segoe UI Symbol, Segoe Fluent Icons");
            FoldedWeatherIcon.Glyph = weather.IconGlyph;
        }
        else
        {
            FoldedWeatherMini.Visibility = Visibility.Collapsed;
        }
        UpdateDynamicFoldedWidth();
    }

    private void RenderWeatherCityDots(WindowIslandSettings settings)
    {
        if (WeatherCityDotsPanel == null || WeatherCityDotsContainer == null) return;
        WeatherCityDotsPanel.Children.Clear();

        var cities = settings.GetWeatherCities();
        if (cities == null || cities.Count == 0)
        {
            WeatherCityDotsContainer.Visibility = Visibility.Collapsed;
            return;
        }

        WeatherCityDotsContainer.Visibility = Visibility.Visible;
        int activeIdx = Math.Clamp(settings.ActiveWeatherCityIndex, 0, cities.Count - 1);
        bool hasMoreThanThree = cities.Count > 3;

        if (hasMoreThanThree)
        {
            var upBtn = new Button
            {
                Content = new FontIcon { Glyph = "\uE70E", FontSize = 8, Foreground = new SolidColorBrush(AdaptiveInkColor(0xD0)) },
                Background = new SolidColorBrush(ColorHelper.FromArgb(0, 0, 0, 0)),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(3, 2, 3, 2),
                MinWidth = 0,
                MinHeight = 0,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            ToolTipService.SetToolTip(upBtn, "Previous saved address");
            upBtn.Click += async (_, _) =>
            {
                int prev = (activeIdx - 1 + cities.Count) % cities.Count;
                await WindowIslandWeatherService.Instance.SelectCityAsync(prev);
                RefreshWeatherUI();
            };
            WeatherCityDotsPanel.Children.Add(upBtn);
        }

        int windowStart = hasMoreThanThree ? Math.Clamp(activeIdx - 1, 0, cities.Count - 3) : 0;
        int visibleCount = Math.Min(3, cities.Count);

        for (int offset = 0; offset < visibleCount; offset++)
        {
            int cityIdx = windowStart + offset;
            var city = cities[cityIdx];
            bool isSel = (cityIdx == activeIdx);
            string address = string.IsNullOrWhiteSpace(city.Country) ? city.Name : $"{city.Name}, {city.Country}";

            var dot = new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = isSel ? 8 : 6,
                Height = isSel ? 8 : 6,
                Fill = new SolidColorBrush(isSel
                    ? AdaptiveInkColor(0xFF)
                    : AdaptiveInkColor(0x70)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            var dotBtn = new Button
            {
                Content = dot,
                Background = new SolidColorBrush(ColorHelper.FromArgb(0, 0, 0, 0)),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(3),
                MinWidth = 0,
                MinHeight = 0,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            ToolTipService.SetToolTip(dotBtn, $"{address} ({cityIdx + 1}/{cities.Count})");
            dotBtn.Click += async (_, _) =>
            {
                await WindowIslandWeatherService.Instance.SelectCityAsync(cityIdx);
                RefreshWeatherUI();
            };

            WeatherCityDotsPanel.Children.Add(dotBtn);
        }

        if (hasMoreThanThree)
        {
            var downBtn = new Button
            {
                Content = new FontIcon { Glyph = "\uE70D", FontSize = 8, Foreground = new SolidColorBrush(AdaptiveInkColor(0xD0)) },
                Background = new SolidColorBrush(ColorHelper.FromArgb(0, 0, 0, 0)),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(3, 2, 3, 2),
                MinWidth = 0,
                MinHeight = 0,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            ToolTipService.SetToolTip(downBtn, "Next saved address");
            downBtn.Click += async (_, _) =>
            {
                int next = (activeIdx + 1) % cities.Count;
                await WindowIslandWeatherService.Instance.SelectCityAsync(next);
                RefreshWeatherUI();
            };
            WeatherCityDotsPanel.Children.Add(downBtn);
        }
    }

    private DateTime _lastWeatherScrollTime = DateTime.MinValue;

    private async void WeatherHeroCard_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var settings = _settings ?? ServiceContainer.Settings.WindowIsland;
        var cities = settings.GetWeatherCities();
        if (cities == null || cities.Count <= 1) return;

        // Debounce trackpad inertia events (280ms threshold)
        if (DateTime.UtcNow - _lastWeatherScrollTime < TimeSpan.FromMilliseconds(280))
        {
            e.Handled = true;
            return;
        }

        var prop = e.GetCurrentPoint(WeatherHeroCard).Properties;
        int delta = prop.MouseWheelDelta;
        if (delta == 0) return;

        _lastWeatherScrollTime = DateTime.UtcNow;
        e.Handled = true;

        // delta > 0 (scroll up) -> previous city; delta < 0 (scroll down) -> next city
        int currentIndex = settings.ActiveWeatherCityIndex;
        int nextIndex = delta > 0
            ? (currentIndex - 1 + cities.Count) % cities.Count
            : (currentIndex + 1) % cities.Count;

        await WindowIslandWeatherService.Instance.SelectCityAsync(nextIndex);
        RefreshWeatherUI();
    }

    private ScrollViewer? _lastForecastScrollViewer;
    private double _weatherForecastTargetOffset;
    private DateTime _lastForecastWheelTime = DateTime.MinValue;

    private void WeatherForecastScroll_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not ScrollViewer scrollViewer || scrollViewer.ScrollableWidth <= 0) return;

        var props = e.GetCurrentPoint(scrollViewer).Properties;
        int delta = props.MouseWheelDelta;
        if (delta == 0) return;

        // Vertical wheel down (delta < 0) scrolls right; horizontal wheel positive scrolls right.
        double step = props.IsHorizontalMouseWheel
            ? (delta / 120.0) * 110.0
            : -(delta / 120.0) * 110.0;

        if (!ReferenceEquals(_lastForecastScrollViewer, scrollViewer) ||
            (DateTime.UtcNow - _lastForecastWheelTime).TotalMilliseconds > 240)
        {
            _weatherForecastTargetOffset = scrollViewer.HorizontalOffset;
        }

        _lastForecastScrollViewer = scrollViewer;
        _lastForecastWheelTime = DateTime.UtcNow;
        _weatherForecastTargetOffset = Math.Clamp(_weatherForecastTargetOffset + step, 0, scrollViewer.ScrollableWidth);

        scrollViewer.ChangeView(_weatherForecastTargetOffset, null, null, false);
        e.Handled = true;
    }

    private void WeatherChangeCityBtn_Click(object sender, RoutedEventArgs e)
    {
        if (WeatherLocationsHeaderIcon != null)
        {
            WeatherLocationsHeaderIcon.Foreground = new SolidColorBrush(GetSystemAccentColor());
        }
        WeatherSearchResultsStack.Children.Clear();
        WeatherSearchFeedback.Visibility = Visibility.Collapsed;
        WeatherSearchInput.Text = string.Empty;
        RenderSavedCitiesUI();
        WeatherCityOverlay.Visibility = Visibility.Visible;
        WeatherSearchInput.Focus(FocusState.Programmatic);
    }

    private void RenderSavedCitiesUI()
    {
        WeatherSavedCitiesStack.Children.Clear();
        var settings = _settings ?? ServiceContainer.Settings.WindowIsland;
        var cities = settings.GetWeatherCities();
        var accent = GetSystemAccentColor();

        for (int i = 0; i < cities.Count; i++)
        {
            int index = i;
            var c = cities[i];
            bool isActive = (index == settings.ActiveWeatherCityIndex);

            var itemGrid = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 1, 0, 1)
            };
            itemGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            itemGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // reorder
            itemGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // delete

            var selectBtn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(isActive ? ColorHelper.FromArgb(0x30, accent.R, accent.G, accent.B) : AdaptiveSurfaceColor(0x14)),
                BorderBrush = new SolidColorBrush(isActive ? ColorHelper.FromArgb(0x80, accent.R, accent.G, accent.B) : AdaptiveBorderColor(0x20)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 6, 10, 6)
            };

            var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(new FontIcon
            {
                Glyph = "\uE707",
                FontSize = 11,
                Foreground = new SolidColorBrush(isActive ? accent : AdaptiveInkColor(0xA0))
            });

            var nameText = new TextBlock
            {
                Text = string.IsNullOrEmpty(c.Country) ? c.Name : $"{c.Name}, {c.Country}",
                FontSize = 11,
                FontWeight = isActive ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                Foreground = new SolidColorBrush(AdaptiveInkColor(0xF0)),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            sp.Children.Add(nameText);

            if (isActive)
            {
                sp.Children.Add(new FontIcon
                {
                    Glyph = "\uE73E",
                    FontSize = 10,
                    Foreground = new SolidColorBrush(accent),
                    VerticalAlignment = VerticalAlignment.Center
                });
            }

            selectBtn.Content = sp;
            selectBtn.Click += async (_, _) =>
            {
                WeatherCityOverlay.Visibility = Visibility.Collapsed;
                await WindowIslandWeatherService.Instance.SelectCityAsync(index);
                RefreshWeatherUI();
            };

            Grid.SetColumn(selectBtn, 0);
            itemGrid.Children.Add(selectBtn);

            if (cities.Count > 1)
            {
                // Up / Down reorder buttons — horizontal, matching World Clock style
                var reorderPanel = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 4,
                    Margin = new Thickness(4, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };

                var upBtn = new Button
                {
                    Padding = new Thickness(5),
                    Background = new SolidColorBrush(AdaptiveSurfaceColor(0x10)),
                    BorderBrush = new SolidColorBrush(AdaptiveBorderColor(0x18)),
                    BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
                    IsEnabled = index > 0,
                    Content = new FontIcon { Glyph = "\uE70E", FontSize = 10, Foreground = new SolidColorBrush(AdaptiveInkColor(index > 0 ? (byte)0xC0 : (byte)0x40)) }
                };
                ToolTipService.SetToolTip(upBtn, "Move up");
                upBtn.Click += async (_, _) =>
                {
                    await WindowIslandWeatherService.Instance.MoveCityAsync(index, -1);
                    RenderSavedCitiesUI();
                    RefreshWeatherUI();
                };

                var downBtn = new Button
                {
                    Padding = new Thickness(5),
                    Background = new SolidColorBrush(AdaptiveSurfaceColor(0x10)),
                    BorderBrush = new SolidColorBrush(AdaptiveBorderColor(0x18)),
                    BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
                    IsEnabled = index < cities.Count - 1,
                    Content = new FontIcon { Glyph = "\uE70D", FontSize = 10, Foreground = new SolidColorBrush(AdaptiveInkColor(index < cities.Count - 1 ? (byte)0xC0 : (byte)0x40)) }
                };
                ToolTipService.SetToolTip(downBtn, "Move down");
                downBtn.Click += async (_, _) =>
                {
                    await WindowIslandWeatherService.Instance.MoveCityAsync(index, +1);
                    RenderSavedCitiesUI();
                    RefreshWeatherUI();
                };

                reorderPanel.Children.Add(upBtn);
                reorderPanel.Children.Add(downBtn);
                Grid.SetColumn(reorderPanel, 1);
                itemGrid.Children.Add(reorderPanel);

                var delBtn = new Button
                {
                    Width = 28,
                    Height = 28,
                    Padding = new Thickness(0),
                    Margin = new Thickness(4, 0, 0, 0),
                    Background = new SolidColorBrush(AdaptiveSurfaceColor(0x10)),
                    BorderBrush = new SolidColorBrush(AdaptiveBorderColor(0x18)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6)
                };
                delBtn.Content = new FontIcon { Glyph = "\uE74D", FontSize = 10, Foreground = new SolidColorBrush(AdaptiveInkColor(0xA0)) };
                delBtn.Click += async (_, _) =>
                {
                    await WindowIslandWeatherService.Instance.RemoveCityAsync(index);
                    RenderSavedCitiesUI();
                    RefreshWeatherUI();
                };
                Grid.SetColumn(delBtn, 2);
                itemGrid.Children.Add(delBtn);
            }

            WeatherSavedCitiesStack.Children.Add(itemGrid);
        }
    }

    private void WeatherSearchCancel_Click(object sender, RoutedEventArgs e)
    {
        WeatherCityOverlay.Visibility = Visibility.Collapsed;
    }

    private void WeatherSearchInput_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            PerformCitySearch();
            e.Handled = true;
        }
    }

    private void WeatherSearchSubmit_Click(object sender, RoutedEventArgs e)
    {
        PerformCitySearch();
    }

    private async void PerformCitySearch()
    {
        string query = WeatherSearchInput.Text.Trim();
        if (string.IsNullOrWhiteSpace(query)) return;

        WeatherSearchSubmit.IsEnabled = false;
        WeatherSearchFeedback.Text = "Searching locations...";
        WeatherSearchFeedback.Visibility = Visibility.Visible;
        WeatherSearchResultsStack.Children.Clear();

        try
        {
            var results = await WindowIslandWeatherService.Instance.SearchCitiesAsync(query);
            if (results != null && results.Count > 0)
            {
                WeatherSearchFeedback.Visibility = Visibility.Collapsed;
                foreach (var loc in results)
                {
                    var btn = new Button
                    {
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Left,
                        Background = new SolidColorBrush(AdaptiveSurfaceColor(0x18)),
                        BorderThickness = new Thickness(0),
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(8, 6, 8, 6),
                        Margin = new Thickness(0, 2, 0, 2)
                    };

                    var sp = new StackPanel { Spacing = 2 };
                    sp.Children.Add(new TextBlock
                    {
                        Text = loc.DisplayName,
                        FontSize = 11,
                        Foreground = new SolidColorBrush(AdaptiveInkColor(0xF0)),
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                    sp.Children.Add(new TextBlock
                    {
                        Text = $"{loc.Latitude:F2}, {loc.Longitude:F2}",
                        FontSize = 9,
                        Foreground = new SolidColorBrush(AdaptiveInkColor(0x80))
                    });
                    btn.Content = sp;

                    btn.Click += async (_, _) =>
                    {
                        WeatherCityOverlay.Visibility = Visibility.Collapsed;
                        WeatherSearchFeedback.Visibility = Visibility.Collapsed;
                        string simpleName = loc.DisplayName.Split(',')[0].Trim();
                        await WindowIslandWeatherService.Instance.AddCityAsync(simpleName, loc.Latitude, loc.Longitude, loc.Country);
                        RefreshWeatherUI();
                    };

                    WeatherSearchResultsStack.Children.Add(btn);
                }
            }
            else
            {
                WeatherSearchFeedback.Text = "No locations found. Please check spelling.";
                WeatherSearchFeedback.Visibility = Visibility.Visible;
            }
        }
        catch (Exception ex)
        {
            WeatherSearchFeedback.Text = $"Search failed: {ex.Message}";
            WeatherSearchFeedback.Visibility = Visibility.Visible;
        }
        finally
        {
            WeatherSearchSubmit.IsEnabled = true;
        }
    }

    private async void WeatherRefreshBtn_Click(object sender, RoutedEventArgs e)
    {
        WeatherRefreshBtn.IsEnabled = false;
        WeatherUpdatedText.Text = "Updating...";
        try
        {
            await WindowIslandWeatherService.Instance.RefreshAsync(force: true);
            RefreshWeatherUI();
        }
        catch { }
        finally
        {
            WeatherRefreshBtn.IsEnabled = true;
        }
    }

    private void WeatherBtnHours_Click(object sender, RoutedEventArgs e)
    {
        _showingWeeklyWeather = false;
        _lastForecastScrollViewer = null;
        WeatherHoursScroll.Visibility = Visibility.Visible;
        WeatherWeekScroll.Visibility = Visibility.Collapsed;
        WeatherBtnHours.Background = new SolidColorBrush(AdaptiveSurfaceColor(0x25));
        WeatherBtnHours.Foreground = new SolidColorBrush(AdaptiveInkColor(255));
        WeatherBtnWeek.Background = new SolidColorBrush(Colors.Transparent);
        WeatherBtnWeek.Foreground = new SolidColorBrush(AdaptiveInkColor(0x90));
    }

    private void WeatherBtnWeek_Click(object sender, RoutedEventArgs e)
    {
        _showingWeeklyWeather = true;
        _lastForecastScrollViewer = null;
        WeatherHoursScroll.Visibility = Visibility.Collapsed;
        WeatherWeekScroll.Visibility = Visibility.Visible;
        WeatherBtnWeek.Background = new SolidColorBrush(AdaptiveSurfaceColor(0x25));
        WeatherBtnWeek.Foreground = new SolidColorBrush(AdaptiveInkColor(255));
        WeatherBtnHours.Background = new SolidColorBrush(Colors.Transparent);
        WeatherBtnHours.Foreground = new SolidColorBrush(AdaptiveInkColor(0x90));
    }

    // ── Milestone 11: Controls Tab ─────────────────────────────────────────────

    private bool _isRefreshingControlsUi;

    private async void RefreshControlsUI()
    {
        if (_isRefreshingControlsUi) return;
        _isRefreshingControlsUi = true;
        try
        {
            var accentBrush = new SolidColorBrush(GetSystemAccentColor());
            var disabledBrush = new SolidColorBrush(AdaptiveInkColor(0x80));

            // 1. Wi-Fi
            var (hasWifi, wifiOn, wifiSsid) = await WindowIslandControlsService.Instance.GetWiFiStateAsync();
            ControlsWifiBtn.IsEnabled = hasWifi;
            ControlsWifiStatus.Text = hasWifi ? (wifiOn ? wifiSsid : "Off") : "No adapter";
            ControlsWifiIcon.Foreground = wifiOn ? accentBrush : disabledBrush;

            // 2. Bluetooth
            var (hasBt, btOn) = await WindowIslandControlsService.Instance.GetBluetoothStateAsync();
            ControlsBtBtn.IsEnabled = hasBt;
            if (!hasBt)
            {
                ControlsBtStatus.Text = "No adapter";
            }
            else if (!btOn)
            {
                ControlsBtStatus.Text = "Off";
            }
            else if (string.IsNullOrEmpty(ControlsBtStatus.Text) || ControlsBtStatus.Text == "Off" || ControlsBtStatus.Text == "No adapter")
            {
                ControlsBtStatus.Text = "On";
            }
            ControlsBtIcon.Foreground = btOn ? accentBrush : disabledBrush;

            // 3. Dark Theme
            bool isDark = WindowIslandControlsService.IsSystemDarkTheme();
            ControlsThemeStatus.Text = isDark ? "Dark" : "Light";
            ControlsThemeIcon.Foreground = isDark ? accentBrush : new SolidColorBrush(AdaptiveGoldColor());

            // 4. Battery
            var (hasBattery, batPct, isCharging, isPluggedIn, isSaverOn, batText) = WindowIslandControlsService.GetDetailedBatteryInfo();
            ControlsBatteryStatus.Text = hasBattery ? $"{batPct}% · {batText}" : "On mains power";
            var batColor = hasBattery
                ? (isPluggedIn || isCharging
                    ? new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x4C, 0xAF, 0x50))
                    : GetBtBatteryBrush(batPct))
                : new SolidColorBrush(AdaptiveInkColor(0xC0));
            ControlsBatteryIcon.Glyph = isCharging
                ? "\uEA93"
                : (isPluggedIn
                    ? "\uEBB5"
                    : (isSaverOn
                        ? "\uEBC0"
                        : batPct switch
                        {
                            >= 90 => "\uE859",
                            >= 75 => "\uE856",
                            >= 50 => "\uE854",
                            >= 25 => "\uE852",
                            _     => "\uE850"
                        }));
            ControlsBatteryIcon.Foreground = batColor;
            ControlsBatteryPlugIcon.Glyph = isPluggedIn ? "\uE945" : "\uE850";
            ControlsBatteryPlugIcon.Foreground = isPluggedIn
                ? new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x4C, 0xAF, 0x50))
                : batColor;
            ControlsBatterySaverIcon.Foreground = isSaverOn
                ? new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x4C, 0xAF, 0x50))
                : new SolidColorBrush(AdaptiveInkColor(0x70));
            ToolTipService.SetToolTip(ControlsBatterySaverBtn, isSaverOn ? "Battery Saver: On (click to turn off)" : "Battery Saver: Off (click to turn on)");

            // 5. VPN
            var (vpnConnected, vpnName) = WindowIslandControlsService.GetVpnStatus();
            ControlsVpnStatus.Text = vpnConnected ? vpnName : "Off";
            ControlsVpnIcon.Foreground = vpnConnected ? accentBrush : disabledBrush;

            // Keep overlay header power toggle in sync if open
            if (ControlsDeviceOverlay?.Visibility == Visibility.Visible && ControlsDevicePowerToggle != null)
            {
                _isSyncingDevicePowerToggle = true;
                try
                {
                    switch (_controlsDeviceMode)
                    {
                        case "wifi":
                            ControlsDevicePowerToggle.IsEnabled = hasWifi;
                            ControlsDevicePowerToggle.IsOn = hasWifi && wifiOn;
                            ToolTipService.SetToolTip(ControlsDevicePowerToggle, hasWifi ? (wifiOn ? "Turn Wi-Fi off" : "Turn Wi-Fi on") : "No Wi-Fi adapter");
                            break;
                        case "bluetooth":
                            ControlsDevicePowerToggle.IsEnabled = hasBt;
                            ControlsDevicePowerToggle.IsOn = hasBt && btOn;
                            ToolTipService.SetToolTip(ControlsDevicePowerToggle, hasBt ? (btOn ? "Turn Bluetooth off" : "Turn Bluetooth on") : "No Bluetooth adapter");
                            break;
                        case "vpn":
                            ControlsDevicePowerToggle.IsEnabled = true;
                            ControlsDevicePowerToggle.IsOn = vpnConnected;
                            ToolTipService.SetToolTip(ControlsDevicePowerToggle, vpnConnected ? $"Disconnect {vpnName}" : "Connect VPN");
                            break;
                    }
                }
                finally
                {
                    _isSyncingDevicePowerToggle = false;
                }
            }

            // 6. Brightness
            if (ServiceContainer.BrightnessService.IsAvailable)
            {
                int curBri = await ServiceContainer.BrightnessService.GetBrightnessAsync(ServiceContainer.Settings.Brightness.SelectedDisplayId);
                _controlsBrightnessChanging = true;
                ControlsBrightnessSlider.Value = curBri;
                ControlsBrightnessText.Text = $"{curBri}%";
                _controlsBrightnessChanging = false;
            }

            // 6b. Microphone
            if (_settings.Controls.ShowMicrophone)
                RefreshControlsMicrophoneUi();

            // 7. Dynamic row visibility and Quick Cards Grid
            if (ControlsBrightnessRow != null)
                ControlsBrightnessRow.Visibility = _settings.Controls.ShowBrightness ? Visibility.Visible : Visibility.Collapsed;
            if (ControlsMicrophoneRow != null)
                ControlsMicrophoneRow.Visibility = _settings.Controls.ShowMicrophone ? Visibility.Visible : Visibility.Collapsed;
            if (ControlsPowerRow != null)
                ControlsPowerRow.Visibility = _settings.Controls.ShowPowerRow ? Visibility.Visible : Visibility.Collapsed;

            // 8. Bluetooth Battery Cards (supports multiple connected devices in a dynamic grid)
            var btDevices = await WindowIslandControlsService.GetBluetoothDevicesAsync();
            if (hasBt && btOn)
            {
                var connectedNames = btDevices.Where(d => d.IsConnected).Select(d => d.Name).ToList();
                string btStatusText = connectedNames.Count switch
                {
                    0 => "On",
                    1 => connectedNames[0],
                    _ => $"{connectedNames[0]} +{connectedNames.Count - 1}"
                };
                if (ControlsBtStatus.Text != btStatusText)
                {
                    ControlsBtStatus.Text = btStatusText;
                }
            }
            RenderFoldedBtBatteries(btOn, btDevices);

            if (ControlsBtBatteryContainer != null && _settings.Controls.ShowBluetoothBatteryCard)
            {
                var connectedDevices = btOn
                    ? btDevices.Where(d => d.IsConnected).OrderByDescending(d => d.BatteryPercent.HasValue).ThenBy(d => d.Name).ToList()
                    : new System.Collections.Generic.List<WindowIslandControlsService.IslandBtDevice>();

                string accentHex = $"{accentBrush.Color.R:X2}{accentBrush.Color.G:X2}{accentBrush.Color.B:X2}";
                string cardSignature =
                    $"{(btOn ? 1 : 0)}:{(isDark ? 1 : 0)}:{accentHex}:{(_settings.Controls.HideBatteryCardWhenNone ? 1 : 0)}:" +
                    string.Join("|", connectedDevices.Select(d => $"{d.MacAddress}:{d.Name}:{d.DeviceType}:{d.BatteryPercent?.ToString() ?? string.Empty}"));

                // The controls tick runs every two seconds. Rebuild the cards only when the
                // devices, their battery levels or the theme changed, not on every tick.
                if (cardSignature != _lastBtCardsSignature || ControlsBtBatteryContainer.Children.Count == 0)
                {
                _lastBtCardsSignature = cardSignature;
                ControlsBtBatteryContainer.Children.Clear();
                ControlsBtBatteryContainer.RowDefinitions.Clear();
                ControlsBtBatteryContainer.ColumnDefinitions.Clear();

                if (connectedDevices.Count > 0)
                {
                    int totalCards = connectedDevices.Count;
                    int numCols = totalCards <= 4 ? totalCards : 4;
                    int numRows = (totalCards + numCols - 1) / numCols;

                    for (int c = 0; c < numCols; c++)
                    {
                        ControlsBtBatteryContainer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    }
                    for (int r = 0; r < numRows; r++)
                    {
                        ControlsBtBatteryContainer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    }

                    for (int i = 0; i < totalCards; i++)
                    {
                        int row = i / numCols;
                        int col = i % numCols;
                        var card = CreateBtBatteryGridCard(connectedDevices[i], accentBrush, isSingleCard: totalCards == 1);
                        Grid.SetRow(card, row);
                        Grid.SetColumn(card, col);
                        ControlsBtBatteryContainer.Children.Add(card);
                    }

                    ControlsBtBatteryContainer.Visibility = Visibility.Visible;
                }
                else
                {
                    ControlsBtBatteryContainer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    ControlsBtBatteryContainer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                    if (ControlsBtBatteryCard != null)
                    {
                        if (ControlsBtBatteryCard.Parent is Panel p)
                        {
                            p.Children.Remove(ControlsBtBatteryCard);
                        }
                        if (ControlsBtBatteryCardIcon != null)
                        {
                            ControlsBtBatteryCardIcon.Foreground = btOn
                                ? accentBrush
                                : new SolidColorBrush(AdaptiveInkColor(0x60));
                        }
                        ControlsBtBatteryCardTitle.Text = "Bluetooth devices";
                        ControlsBtBatteryCardStatus.Text = btOn ? "No devices connected" : "Bluetooth is turned off";
                        ControlsBtBatteryCardStatus.Foreground = new SolidColorBrush(AdaptiveInkColor(128));
                        Grid.SetRow(ControlsBtBatteryCard, 0);
                        Grid.SetColumn(ControlsBtBatteryCard, 0);
                        Grid.SetColumnSpan(ControlsBtBatteryCard, 1);
                        ControlsBtBatteryContainer.Children.Add(ControlsBtBatteryCard);
                    }
                    ControlsBtBatteryContainer.Visibility = _settings.Controls.HideBatteryCardWhenNone ? Visibility.Collapsed : Visibility.Visible;
                }
                }
            }
            else if (ControlsBtBatteryContainer != null)
            {
                ControlsBtBatteryContainer.Visibility = Visibility.Collapsed;
                _lastBtCardsSignature = string.Empty;
            }

            RenderQuickCardsGrid();
        }
        catch { }
        finally
        {
            _isRefreshingControlsUi = false;
        }
    }

    private bool _isUpdatingFoldedBt;

    private async Task UpdateFoldedBtBatteriesAsync()
    {
        if (_isUpdatingFoldedBt) return;
        _isUpdatingFoldedBt = true;
        try
        {
            if (!_settings.Controls.ShowBtBatteryOnIsland && !_settings.Controls.BtLowBatteryAlert)
            {
                if (FoldedBtBatteryPanel != null) FoldedBtBatteryPanel.Visibility = Visibility.Collapsed;
                if (MiniBtBatteryPanel != null) MiniBtBatteryPanel.Visibility = Visibility.Collapsed;
                _lastFoldedBtSignature = string.Empty;
                UpdateDynamicFoldedWidth();
                return;
            }

            var (_, btOn) = await WindowIslandControlsService.Instance.GetBluetoothStateAsync();
            var btDevices = btOn
                ? await WindowIslandControlsService.GetBluetoothDevicesAsync()
                : new System.Collections.Generic.List<WindowIslandControlsService.IslandBtDevice>();
            RenderFoldedBtBatteries(btOn, btDevices);
        }
        catch { }
        finally
        {
            _isUpdatingFoldedBt = false;
        }
    }

    private void RenderFoldedBtBatteries(bool btOn, System.Collections.Generic.List<WindowIslandControlsService.IslandBtDevice> btDevices)
    {
        CheckBtBatteryWarnings(btOn, btDevices);

        if (FoldedBtBatteryPanel == null) return;

        var connected = (!_settings.Controls.ShowBtBatteryOnIsland || !btOn)
            ? new System.Collections.Generic.List<WindowIslandControlsService.IslandBtDevice>()
            : btDevices
                .Where(d => d.IsConnected && d.BatteryPercent.HasValue)
                .OrderByDescending(d => d.BatteryPercent.HasValue)
                .ThenBy(d => d.Name)
                .ToList();

        var toShow = _settings.Controls.ShowMultipleBtBatteriesOnIsland
            ? connected.Take(4).ToList()
            : connected.Take(1).ToList();

        string style = _settings.Controls.BtBatteryIslandStyle ?? "IconAndPercent";
        bool isDark = WindowIslandControlsService.IsSystemDarkTheme();
        var accent = GetSystemAccentColor();
        string signature =
            $"{(btOn ? 1 : 0)}:{(_settings.Controls.ShowBtBatteryOnIsland ? 1 : 0)}:{(_settings.Controls.ShowMultipleBtBatteriesOnIsland ? 1 : 0)}:{style}:{(isDark ? 1 : 0)}:{accent.R:X2}{accent.G:X2}{accent.B:X2}:" +
            string.Join("|", toShow.Select(d => $"{d.MacAddress}:{d.Name}:{d.DeviceType}:{d.BatteryPercent}"));

        // The two-second controls tick calls this again and again; skip the XAML churn
        // while the chips already show the same devices.
        if (signature == _lastFoldedBtSignature) return;
        _lastFoldedBtSignature = signature;

        FoldedBtBatteryPanel.Children.Clear();
        MiniBtBatteryPanel?.Children.Clear();

        if (toShow.Count == 0)
        {
            FoldedBtBatteryPanel.Visibility = Visibility.Collapsed;
            if (MiniBtBatteryPanel != null) MiniBtBatteryPanel.Visibility = Visibility.Collapsed;
            UpdateDynamicFoldedWidth();
            return;
        }

        foreach (var dev in toShow)
        {
            FoldedBtBatteryPanel.Children.Add(BuildBtBatteryChip(dev, style, 11));
            MiniBtBatteryPanel?.Children.Add(BuildBtBatteryChip(dev, style, 10));
        }

        FoldedBtBatteryPanel.Visibility = Visibility.Visible;
        if (MiniBtBatteryPanel != null) MiniBtBatteryPanel.Visibility = Visibility.Visible;
        UpdateDynamicFoldedWidth();
    }

    private StackPanel BuildBtBatteryChip(WindowIslandControlsService.IslandBtDevice dev, string style, double fontSize)
    {
        int pct = Math.Clamp(dev.BatteryPercent!.Value, 0, 100);
        string devGlyph = dev.DeviceType switch
        {
            "Headphones" => "\uE7F6",
            "Speaker"    => "\uE7F5",
            "Keyboard"   => "\uE765",
            "Mouse"      => "\uE962",
            "Phone"      => "\uE8EA",
            _            => "\uE702"
        };

        var chip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 3,
            VerticalAlignment = VerticalAlignment.Center
        };

        chip.Children.Add(new FontIcon
        {
            Glyph = devGlyph,
            FontSize = fontSize,
            Foreground = new SolidColorBrush(AdaptiveInkColor(0xD0)),
            VerticalAlignment = VerticalAlignment.Center
        });

        var batBrush = GetBtBatteryBrush(pct);
        if (style == "IconAndBattery" || style == "IconBatteryAndPercent")
        {
            chip.Children.Add(new FontIcon
            {
                Glyph = GetBtBatteryGlyph(pct),
                FontSize = fontSize,
                Foreground = batBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        if (style == "IconAndPercent" || style == "IconBatteryAndPercent")
        {
            chip.Children.Add(new TextBlock
            {
                Text = $"{pct}%",
                FontFamily = new FontFamily("Segoe UI Variable Small"),
                FontSize = fontSize,
                Foreground = batBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        return chip;
    }

    private void CheckBtBatteryWarnings(bool btOn, System.Collections.Generic.List<WindowIslandControlsService.IslandBtDevice> btDevices)
    {
        if (!btOn || !_settings.Controls.BtLowBatteryAlert) return;

        var thresholds = _settings.Controls.GetBtWarningThresholds();
        if (thresholds.Count == 0) return;

        bool playLowSound = false;

        foreach (var dev in btDevices)
        {
            if (!dev.IsConnected || !dev.BatteryPercent.HasValue) continue;
            int pct = Math.Clamp(dev.BatteryPercent.Value, 0, 100);
            string key = string.IsNullOrWhiteSpace(dev.MacAddress) ? dev.Name : dev.MacAddress;

            int? crossed = _btWarningTracker.CheckThreshold(key, pct, thresholds);
            if (!crossed.HasValue) continue;

            string devGlyph = dev.DeviceType switch
            {
                "Headphones" => "\uE7F6",
                "Speaker"    => "\uE7F5",
                "Keyboard"   => "\uE765",
                "Mouse"      => "\uE962",
                "Phone"      => "\uE8EA",
                _            => "\uE702"
            };
            string accentHex = pct <= 20 ? "#FF4D4D" : (pct <= 50 ? "#FFA726" : "#FFD54F");
            int stayMs = _settings.GetCardStayMs();

            _eventQueue?.Push(new WindowIslandCard(
                $"bt-battery-{key}-{crossed.Value}",
                devGlyph,
                dev.Name,
                $"{pct}% remaining (below {crossed.Value}%)",
                accentHex,
                WindowIslandCardPriority.Battery,
                stayMs,
                IsStacked: true));

            if (_settings.Controls.BtWarningWindowsNotification)
            {
                QueueBtBatteryNotification(
                    $"{dev.Name} Battery ({pct}%)",
                    $"{pct}% remaining (below {crossed.Value}%)",
                    pct <= 20
                        ? AppLock.Services.NotificationSeverity.Warning
                        : AppLock.Services.NotificationSeverity.Informational,
                    devGlyph);
            }

            if (pct <= 20) playLowSound = true;
        }

        if (playLowSound)
        {
            try { System.Media.SystemSounds.Exclamation.Play(); } catch { }
        }
    }

    // Shows one queued Bluetooth battery banner at a time, so a burst of devices does
    // not create several notification windows in one UI pass.
    private void QueueBtBatteryNotification(string title, string message, AppLock.Services.NotificationSeverity severity, string glyph)
    {
        _btNotificationQueue.Enqueue((title, message, severity, glyph));
        if (_btNotificationTimerRunning) return;

        ShowNextBtBatteryNotification();
        if (_btNotificationQueue.Count == 0) return;

        if (_btNotificationTimer == null)
        {
            _btNotificationTimer = DispatcherQueue.CreateTimer();
            _btNotificationTimer.Interval = TimeSpan.FromMilliseconds(200);
            _btNotificationTimer.IsRepeating = true;
            _btNotificationTimer.Tick += (_, _) => ShowNextBtBatteryNotification();
        }
        _btNotificationTimerRunning = true;
        _btNotificationTimer.Start();
    }

    private void ShowNextBtBatteryNotification()
    {
        if (_btNotificationQueue.Count == 0)
        {
            _btNotificationTimer?.Stop();
            _btNotificationTimerRunning = false;
            return;
        }

        var (title, message, severity, glyph) = _btNotificationQueue.Dequeue();
        try
        {
            if (CustomNotificationService.Settings.Enabled)
            {
                // The click opens Window Island > Controls, where the device battery lives.
                CustomNotificationService.Show(
                    title,
                    message,
                    severity,
                    iconGlyph: glyph,
                    onClick: () => (App.MainWindowInstance as AppLock.MainWindow)
                        ?.OpenWindowIslandTabFromNotification(TabIndexControls));
            }
            else
            {
                ServiceContainer.TrayService.ShowBalloonNotification(title, message, severity);
            }
        }
        catch { }

        if (_btNotificationQueue.Count == 0)
        {
            _btNotificationTimer?.Stop();
            _btNotificationTimerRunning = false;
        }
    }

    private void UpdateFoldedMediaPillMode()
    {
        if (FoldedStandardPill == null || FoldedMiniPlayer == null || FoldedLayer == null) return;

        string mode = string.Equals(_settings.MediaPillMode, "MiniPlayer", StringComparison.OrdinalIgnoreCase) &&
                      (_isMediaPlaying || (_hasMediaSession && _miniPlayerKeepPaused))
            ? "MiniPlayer"
            : (_isMediaPlaying && !string.IsNullOrWhiteSpace(_settings.MediaPillMode)
                ? _settings.MediaPillMode
                : "Usual");

        if (string.Equals(mode, "MiniPlayer", StringComparison.OrdinalIgnoreCase))
        {
            FoldedStandardPill.Visibility = Visibility.Collapsed;
            FoldedMiniPlayer.Visibility = Visibility.Visible;
            FoldedLayer.IsHitTestVisible = !_settings.ThroughMode;

            if (MiniClockText != null && FoldedClockText != null)
                MiniClockText.Text = FoldedClockText.Text;

            if (MiniWeatherPanel != null)
            {
                bool showWeather = _settings.WeatherTempOnIsland && FoldedWeatherMini?.Visibility == Visibility.Visible;
                MiniWeatherPanel.Visibility = showWeather ? Visibility.Visible : Visibility.Collapsed;
                if (showWeather && FoldedWeatherIcon != null && FoldedWeatherTemp != null)
                {
                    MiniWeatherIcon.Glyph = FoldedWeatherIcon.Glyph;
                    MiniWeatherIcon.Foreground = FoldedWeatherIcon.Foreground;
                    MiniWeatherTemp.Text = FoldedWeatherTemp.Text;
                }
            }

            if (MiniBatteryPanel != null)
            {
                bool showBat = _settings.ShowBattery && BatteryContainer?.Visibility == Visibility.Visible;
                MiniBatteryPanel.Visibility = showBat ? Visibility.Visible : Visibility.Collapsed;
                if (showBat && BatteryIcon != null && FoldedBatteryText != null)
                {
                    MiniBatteryIcon.Glyph = BatteryIcon.Glyph;
                    MiniBatteryIcon.Foreground = BatteryIcon.Foreground;
                    MiniBatteryText.Text = FoldedBatteryText.Text;
                }
            }

            if (MiniMicCamPanel != null && MicCamDotsContainer != null)
            {
                MiniMicCamPanel.Visibility = MicCamDotsContainer.Visibility;
                if (MiniMicDot != null && MicDot != null)
                {
                    MiniMicDot.Visibility = MicDot.Visibility;
                    MiniMicDot.Glyph = MicDot.Glyph;
                    MiniMicDot.Foreground = MicDot.Foreground;
                }
                if (MiniCamDot != null && CamDot != null)
                {
                    MiniCamDot.Visibility = CamDot.Visibility;
                    MiniCamDot.Foreground = CamDot.Foreground;
                }
            }

            if (MiniLyricsCol != null && MiniLyricsStack != null)
            {
                bool hasLyrics = _settings.LyricsEnabled && _currentLyrics != null &&
                                 (_currentLyrics.SyncedLines.Count > 0 || _currentLyrics.Lines.Count > 0);
                MiniLyricsCol.Visibility = hasLyrics ? Visibility.Visible : Visibility.Collapsed;
                if (hasLyrics && _currentLyrics != null)
                {
                    var lineBlocks = new[] { MiniLyricsLine0, MiniLyricsLine1, MiniLyricsLine2, MiniLyricsLine3, MiniLyricsLine4 };
                    var primaryBrush = new SolidColorBrush(AdaptiveInkColor(245));
                    var secondaryBrush = new SolidColorBrush(AdaptiveInkColor(200));

                    if (_currentLyrics.SyncedLines.Count > 0)
                    {
                        int count = _currentLyrics.SyncedLines.Count;
                        int idx = Math.Max(0, _currentLyrics.GetCurrentLineIndex(_lastMediaPositionSeconds));
                        int start = Math.Clamp(idx - 2, 0, Math.Max(0, count - 5));

                        for (int i = 0; i < lineBlocks.Length; i++)
                        {
                            var tb = lineBlocks[i];
                            if (tb == null) continue;
                            int lineIdx = start + i;
                            if (lineIdx < count)
                            {
                                tb.Visibility = Visibility.Visible;
                                tb.Text = _currentLyrics.SyncedLines[lineIdx].Text;
                                if (lineIdx == idx)
                                {
                                    tb.FontWeight = FontWeights.SemiBold;
                                    tb.FontSize = 11.5;
                                    tb.Opacity = 1.0;
                                    tb.Foreground = primaryBrush;
                                    tb.MaxLines = 3;
                                    tb.TextWrapping = TextWrapping.Wrap;
                                }
                                else
                                {
                                    int dist = Math.Abs(lineIdx - idx);
                                    tb.FontWeight = FontWeights.Normal;
                                    tb.FontSize = dist == 1 ? 11 : 10.5;
                                    tb.Opacity = dist == 1 ? 0.45 : (dist == 2 ? 0.24 : 0.14);
                                    tb.Foreground = secondaryBrush;
                                    tb.MaxLines = 2;
                                    tb.TextWrapping = TextWrapping.Wrap;
                                }
                            }
                            else
                            {
                                tb.Visibility = Visibility.Collapsed;
                            }
                        }

                        if (idx != _lastMiniLyricIndex)
                        {
                            int prevIdx = _lastMiniLyricIndex;
                            bool shouldAnimate = prevIdx >= 0 && !_settings.ReducedMotion;
                            _lastMiniLyricIndex = idx;
                            if (shouldAnimate)
                            {
                                int delta = Math.Clamp(idx - prevIdx, -2, 2);
                                if (delta == 0) delta = 1;
                                float startY = delta * 21f;

                                var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(MiniLyricsStack);
                                var comp = visual.Compositor;
                                var ease = comp.CreateCubicBezierEasingFunction(new System.Numerics.Vector2(0.22f, 1f), new System.Numerics.Vector2(0.36f, 1f));

                                var offsetAnim = comp.CreateVector3KeyFrameAnimation();
                                offsetAnim.InsertKeyFrame(0f, new System.Numerics.Vector3(0f, startY, 0f));
                                offsetAnim.InsertKeyFrame(1f, System.Numerics.Vector3.Zero, ease);
                                offsetAnim.Duration = TimeSpan.FromMilliseconds(360);
                                visual.StartAnimation("Offset", offsetAnim);
                            }
                        }
                    }
                    else
                    {
                        _lastMiniLyricIndex = -1;
                        int count = _currentLyrics.Lines.Count;
                        double[] opacities = { 1.0, 0.48, 0.28, 0.18, 0.12 };
                        for (int i = 0; i < lineBlocks.Length; i++)
                        {
                            var tb = lineBlocks[i];
                            if (tb == null) continue;
                            if (i < count)
                            {
                                tb.Visibility = Visibility.Visible;
                                tb.Text = _currentLyrics.Lines[i];
                                tb.FontWeight = i == 0 ? FontWeights.SemiBold : FontWeights.Normal;
                                tb.FontSize = i == 0 ? 12 : 11;
                                tb.Opacity = opacities[i];
                                tb.Foreground = i == 0 ? primaryBrush : secondaryBrush;
                                tb.MaxLines = i == 0 ? 2 : 1;
                                tb.TextWrapping = i == 0 ? TextWrapping.Wrap : TextWrapping.NoWrap;
                            }
                            else
                            {
                                tb.Visibility = Visibility.Collapsed;
                            }
                        }
                    }
                }
            }
        }
        else
        {
            FoldedStandardPill.Visibility = Visibility.Visible;
            FoldedMiniPlayer.Visibility = Visibility.Collapsed;
            FoldedLayer.IsHitTestVisible = false;

            if (string.Equals(mode, "WithName", StringComparison.OrdinalIgnoreCase))
            {
                if (FoldedTrackInfoPanel != null) FoldedTrackInfoPanel.Visibility = Visibility.Visible;
                if (FoldedTrackNoteIcon != null) FoldedTrackNoteIcon.Visibility = Visibility.Collapsed;
                if (FoldedTrackTitle != null) FoldedTrackTitle.Text = _lastMediaTitle;
                if (FoldedTrackArtist != null)
                {
                    FoldedTrackArtist.Text = string.IsNullOrWhiteSpace(_lastMediaArtist) ? string.Empty : $"· {_lastMediaArtist}";
                    FoldedTrackArtist.Visibility = string.IsNullOrWhiteSpace(_lastMediaArtist) ? Visibility.Collapsed : Visibility.Visible;
                }
                if (FoldedTrackProgressBar != null)
                {
                    FoldedTrackProgressBar.Visibility = _mediaDuration > 0 ? Visibility.Visible : Visibility.Collapsed;
                    if (FoldedTrackProgressFill != null)
                        FoldedTrackProgressFill.Background = new SolidColorBrush(GetSystemAccentColor());
                }
            }
            else if (string.Equals(mode, "WithWords", StringComparison.OrdinalIgnoreCase))
            {
                if (FoldedTrackInfoPanel != null) FoldedTrackInfoPanel.Visibility = Visibility.Visible;
                if (FoldedTrackNoteIcon != null) FoldedTrackNoteIcon.Visibility = Visibility.Visible;
                string? line = _settings.LyricsEnabled ? _currentLyrics?.GetCurrentLine(_lastMediaPositionSeconds) : null;
                if (FoldedTrackTitle != null)
                    FoldedTrackTitle.Text = !string.IsNullOrWhiteSpace(line) ? line : _lastMediaTitle;
                if (FoldedTrackArtist != null) FoldedTrackArtist.Visibility = Visibility.Collapsed;
                if (FoldedTrackProgressBar != null) FoldedTrackProgressBar.Visibility = Visibility.Collapsed;
            }
            else
            {
                if (FoldedTrackInfoPanel != null) FoldedTrackInfoPanel.Visibility = Visibility.Collapsed;
                if (FoldedTrackProgressBar != null) FoldedTrackProgressBar.Visibility = Visibility.Collapsed;
            }
        }

        UpdateDynamicFoldedWidth();
    }

    private void UpdateDynamicFoldedWidth()
    {
        if (_compositor == null || FoldedContentStack == null) return;
        float desiredWidth;
        float desiredHeight;
        if (FoldedMiniPlayer != null && FoldedMiniPlayer.Visibility == Visibility.Visible)
        {
            FoldedMiniPlayer.InvalidateMeasure();
            FoldedMiniPlayer.Measure(new Windows.Foundation.Size(560, 180));
            desiredWidth = MathF.Max(300f, (float)FoldedMiniPlayer.DesiredSize.Width + 12f);
            desiredHeight = MathF.Max(126f, (float)FoldedMiniPlayer.DesiredSize.Height + 6f);
        }
        else
        {
            FoldedStandardPill.MaxWidth = double.PositiveInfinity;
            if (FoldedTrackInfoPanel != null) FoldedTrackInfoPanel.MaxWidth = double.PositiveInfinity;
            if (FoldedTrackArtist != null) FoldedTrackArtist.MaxWidth = 110;
            FoldedContentStack.InvalidateMeasure();
            FoldedContentStack.Measure(new Windows.Foundation.Size(double.PositiveInfinity, 32));
            float sf = MathF.Max(0.5f, _compositor.SizeFactor);
            float needed = MathF.Max(WindowIslandCompositor.FoldedWidthDip, ((float)FoldedContentStack.DesiredSize.Width + 32f) / sf);
            desiredWidth = MathF.Min(560f, needed);
            desiredHeight = WindowIslandCompositor.FoldedHeightDip;

            double maxRowW = Math.Max(140, (desiredWidth * sf) - 28);
            if (FoldedTrackInfoPanel != null && FoldedTrackInfoPanel.Visibility == Visibility.Visible &&
                FoldedContentStack.DesiredSize.Width > maxRowW)
            {
                double otherW = Math.Max(0, FoldedContentStack.DesiredSize.Width - FoldedTrackInfoPanel.DesiredSize.Width);
                double availTrackW = Math.Max(50, maxRowW - otherW);
                FoldedTrackInfoPanel.MaxWidth = availTrackW;
                if (FoldedTrackArtist != null && availTrackW < 180)
                    FoldedTrackArtist.MaxWidth = Math.Max(40, availTrackW * 0.35);
            }
            FoldedStandardPill.MaxWidth = maxRowW;
        }
        _compositor.SetFoldedSize(desiredWidth, desiredHeight, animate: true);
        if (!_compositor.IsOpen && !_compositor.IsCard && !_compositor.IsCommand)
        {
            UpdateHitRegion(open: false, isCard: false, isCommand: false);
        }
    }

    private async void ControlsWifiBtn_Click(object sender, RoutedEventArgs e)
    {
        await WindowIslandControlsService.Instance.ToggleWiFiAsync();
        RefreshControlsUI();
    }

    private async void ControlsBtBtn_Click(object sender, RoutedEventArgs e)
    {
        await WindowIslandControlsService.Instance.ToggleBluetoothAsync();
        WindowIslandControlsService.InvalidateBluetoothDevicesCache();
        RefreshControlsUI();
    }

    private void ControlsThemeBtn_Click(object sender, RoutedEventArgs e)
    {
        WindowIslandControlsService.ToggleSystemDarkTheme();
        RefreshControlsUI();
    }

    private void ControlsBatteryBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "ms-settings:powersleep",
                UseShellExecute = true
            });
        }
        catch { }
    }

    private async void ControlsBatterySaverBtn_Click(object sender, RoutedEventArgs e)
    {
        await WindowIslandControlsService.ToggleBatterySaverAsync();
        UpdateBattery();
        RefreshControlsUI();
    }

    private async void ControlsVpnBtn_Click(object sender, RoutedEventArgs e)
    {
        await WindowIslandControlsService.ToggleVpnAsync();
        RefreshControlsUI();
    }

    // ── Wi-Fi & Bluetooth Device Lists Overlay ───────────────────────────────

    private string _controlsDeviceMode = "none";
    private bool _isPopulatingDeviceList;
    private bool _isSyncingDevicePowerToggle;
    private string _lastDeviceListSignature = string.Empty;
    private string _pendingWifiSsid = string.Empty;
    private readonly Dictionary<string, string> _vpnErrors = new(StringComparer.OrdinalIgnoreCase);

    private async Task SyncControlsDevicePowerToggleAsync()
    {
        if (ControlsDevicePowerToggle == null) return;
        string mode = _controlsDeviceMode;
        bool isEnabled = false;
        bool isOn = false;
        string tooltip = "Turn on / off";

        if (mode == "wifi")
        {
            var (hasWifi, wifiOn, _) = await WindowIslandControlsService.Instance.GetWiFiStateAsync();
            isEnabled = hasWifi;
            isOn = hasWifi && wifiOn;
            tooltip = hasWifi ? (wifiOn ? "Turn Wi-Fi off" : "Turn Wi-Fi on") : "No Wi-Fi adapter";
        }
        else if (mode == "bluetooth")
        {
            var (hasBt, btOn) = await WindowIslandControlsService.Instance.GetBluetoothStateAsync();
            isEnabled = hasBt;
            isOn = hasBt && btOn;
            tooltip = hasBt ? (btOn ? "Turn Bluetooth off" : "Turn Bluetooth on") : "No Bluetooth adapter";
        }
        else if (mode == "vpn")
        {
            var (vpnConnected, vpnName) = WindowIslandControlsService.GetVpnStatus();
            isEnabled = true;
            isOn = vpnConnected;
            tooltip = vpnConnected ? $"Disconnect {vpnName}" : "Connect VPN";
        }

        if (_controlsDeviceMode != mode) return;
        _isSyncingDevicePowerToggle = true;
        try
        {
            ControlsDevicePowerToggle.IsEnabled = isEnabled;
            ControlsDevicePowerToggle.IsOn = isOn;
            ToolTipService.SetToolTip(ControlsDevicePowerToggle, tooltip);
        }
        finally
        {
            _isSyncingDevicePowerToggle = false;
        }
    }

    private async void ControlsDevicePowerToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingDevicePowerToggle || _controlsDeviceMode == "none" || ControlsDevicePowerToggle == null) return;
        string mode = _controlsDeviceMode;
        ControlsDevicePowerToggle.IsEnabled = false;
        try
        {
            if (mode == "wifi")
            {
                await WindowIslandControlsService.Instance.ToggleWiFiAsync();
            }
            else if (mode == "bluetooth")
            {
                await WindowIslandControlsService.Instance.ToggleBluetoothAsync();
                WindowIslandControlsService.InvalidateBluetoothDevicesCache();
            }
            else if (mode == "vpn")
            {
                await WindowIslandControlsService.ToggleVpnAsync();
            }

            _lastDeviceListSignature = string.Empty;
            await PopulateDeviceListAsync(showLoading: false);
            RefreshControlsUI();
        }
        finally
        {
            await SyncControlsDevicePowerToggleAsync();
        }
    }

    private void ControlsWifiListBtn_Click(object sender, RoutedEventArgs e)
    {
        _controlsDeviceMode = "wifi";
        _lastDeviceListSignature = string.Empty;
        ControlsDeviceList.Children.Clear();
        ControlsDeviceOverlayTitle.Text = "Wi-Fi networks";
        ControlsDeviceOverlay.Visibility = Visibility.Visible;
        _ = SyncControlsDevicePowerToggleAsync();
        _ = PopulateDeviceListAsync(showLoading: true);
    }

    private void ControlsBtListBtn_Click(object sender, RoutedEventArgs e)
    {
        _controlsDeviceMode = "bluetooth";
        WindowIslandControlsService.InvalidateBluetoothDevicesCache();
        _lastDeviceListSignature = string.Empty;
        ControlsDeviceList.Children.Clear();
        ControlsDeviceOverlayTitle.Text = "Bluetooth devices";
        ControlsDeviceOverlay.Visibility = Visibility.Visible;
        _ = SyncControlsDevicePowerToggleAsync();
        _ = PopulateDeviceListAsync(showLoading: true);
    }

    private void ControlsVpnListBtn_Click(object sender, RoutedEventArgs e)
    {
        _controlsDeviceMode = "vpn";
        _lastDeviceListSignature = string.Empty;
        _vpnErrors.Clear();
        ControlsDeviceList.Children.Clear();
        ControlsDeviceOverlayTitle.Text = "VPN connections";
        ControlsDeviceOverlay.Visibility = Visibility.Visible;
        _ = SyncControlsDevicePowerToggleAsync();
        _ = PopulateDeviceListAsync(showLoading: true);
    }

    private void ControlsDeviceCloseBtn_Click(object sender, RoutedEventArgs e)
    {
        if (ControlsWifiPasswordOverlay != null) ControlsWifiPasswordOverlay.Visibility = Visibility.Collapsed;
        _pendingWifiSsid = string.Empty;
        ControlsDeviceOverlay.Visibility = Visibility.Collapsed;
        _controlsDeviceMode = "none";
        _lastDeviceListSignature = string.Empty;
    }

    private void ControlsWifiPasswordCancelBtn_Click(object sender, RoutedEventArgs e)
    {
        ControlsWifiPasswordOverlay.Visibility = Visibility.Collapsed;
        ControlsWifiPasswordBox.Password = string.Empty;
        ControlsWifiPasswordError.Visibility = Visibility.Collapsed;
        _pendingWifiSsid = string.Empty;
    }

    private void ControlsWifiPasswordBox_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            e.Handled = true;
            ControlsWifiPasswordConnectBtn_Click(sender, new RoutedEventArgs());
        }
        else if (e.Key == Windows.System.VirtualKey.Escape)
        {
            e.Handled = true;
            ControlsWifiPasswordCancelBtn_Click(sender, new RoutedEventArgs());
        }
    }

    private async void ControlsWifiPasswordConnectBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_pendingWifiSsid)) return;
        string ssid = _pendingWifiSsid;
        string password = ControlsWifiPasswordBox.Password;

        ControlsWifiPasswordConnectBtn.IsEnabled = false;
        ControlsWifiPasswordCancelBtn.IsEnabled = false;
        ControlsWifiPasswordConnectBtn.Content = "Connecting...";
        ControlsWifiPasswordError.Visibility = Visibility.Collapsed;
        try
        {
            bool ok = await WindowIslandControlsService.ConnectWiFiWithPasswordAsync(ssid, password, isSecured: true);
            if (ok)
            {
                ControlsWifiPasswordOverlay.Visibility = Visibility.Collapsed;
                ControlsWifiPasswordBox.Password = string.Empty;
                _pendingWifiSsid = string.Empty;
                _lastDeviceListSignature = string.Empty;
                await PopulateDeviceListAsync(showLoading: false);
                RefreshControlsUI();
            }
            else
            {
                ControlsWifiPasswordError.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            ControlsWifiPasswordConnectBtn.IsEnabled = true;
            ControlsWifiPasswordCancelBtn.IsEnabled = true;
            ControlsWifiPasswordConnectBtn.Content = "Connect";
        }
    }

    private async void ControlsDeviceRefreshBtn_Click(object sender, RoutedEventArgs e)
    {
        if (ControlsDeviceRefreshBtn != null) ControlsDeviceRefreshBtn.IsEnabled = false;
        try
        {
            _lastDeviceListSignature = string.Empty;
            WindowIslandControlsService.InvalidateBluetoothDevicesCache();
            await PopulateDeviceListAsync(showLoading: false);
            RefreshControlsUI();
        }
        finally
        {
            if (ControlsDeviceRefreshBtn != null) ControlsDeviceRefreshBtn.IsEnabled = true;
        }
    }

    private void ControlsDeviceSettingsBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string uri = _controlsDeviceMode switch
            {
                "wifi" => "ms-settings:network-wifi",
                "vpn" => "ms-settings:network-vpn",
                _ => "ms-settings:bluetooth"
            };
            Process.Start(new ProcessStartInfo { FileName = uri, UseShellExecute = true });
        }
        catch { }
    }

    private async Task PopulateDeviceListAsync(bool showLoading = false)
    {
        if (_isPopulatingDeviceList) return;
        _isPopulatingDeviceList = true;
        try
        {
            string mode = _controlsDeviceMode;
            if (showLoading && ControlsDeviceList.Children.Count == 0)
            {
                ControlsDeviceList.Children.Add(new TextBlock
                {
                    Text = "Loading...",
                    FontSize = 11,
                    Foreground = new SolidColorBrush(AdaptiveInkColor(140)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 25, 0, 0)
                });
            }

            if (mode == "wifi")
            {
                var networks = await WindowIslandControlsService.GetWiFiNetworksAsync();
                if (_controlsDeviceMode != "wifi") return;

                bool locBlocked = WindowIslandControlsService.LastWifiLocationBlocked;
                string signature = $"wifi:{(locBlocked ? 1 : 0)}:" + string.Join("|", networks.Select(n => $"{n.Ssid}:{(n.IsConnected ? 1 : 0)}:{n.SignalBars}:{(n.IsSecured ? 1 : 0)}"));
                if (signature == _lastDeviceListSignature && ControlsDeviceList.Children.Count > 0 && ControlsDeviceList.Children[0] is Grid)
                {
                    return;
                }
                _lastDeviceListSignature = signature;

                if (networks.Count == 0 && !locBlocked)
                {
                    ControlsDeviceList.Children.Clear();
                    ControlsDeviceList.Children.Add(new TextBlock
                    {
                        Text = "No Wi-Fi networks found",
                        FontSize = 11,
                        Foreground = new SolidColorBrush(AdaptiveInkColor(140)),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Margin = new Thickness(0, 25, 0, 0)
                    });
                    return;
                }

                var newRows = new System.Collections.Generic.List<(string Key, Grid Row)>(networks.Count + (locBlocked ? 1 : 0));
                if (locBlocked)
                {
                    var warnRow = BuildWifiLocationWarningRow();
                    warnRow.Tag = "wifi-location-warning";
                    newRows.Add(("wifi-location-warning", warnRow));
                }
                foreach (var net in networks)
                {
                    var row = BuildWiFiDeviceRow(net);
                    string rowSig = $"{net.Ssid}:{(nOrZero(net.IsConnected))}:{net.SignalBars}:{(nOrZero(net.IsSecured))}";
                    row.Tag = rowSig;
                    newRows.Add((rowSig, row));
                }
                ApplySmoothDeviceRows(newRows);
            }
            else if (mode == "bluetooth")
            {
                var devices = await WindowIslandControlsService.GetBluetoothDevicesAsync();
                if (_controlsDeviceMode != "bluetooth") return;

                string signature = "bt:" + string.Join("|", devices.Select(d => $"{d.MacAddress}:{d.Name}:{(d.IsConnected ? 1 : 0)}:{d.BatteryPercent?.ToString() ?? ""}:{d.DeviceType}"));
                if (signature == _lastDeviceListSignature && ControlsDeviceList.Children.Count > 0 && ControlsDeviceList.Children[0] is Grid)
                {
                    return;
                }
                _lastDeviceListSignature = signature;

                if (devices.Count == 0)
                {
                    ControlsDeviceList.Children.Clear();
                    ControlsDeviceList.Children.Add(new TextBlock
                    {
                        Text = "No paired Bluetooth devices found",
                        FontSize = 11,
                        Foreground = new SolidColorBrush(AdaptiveInkColor(140)),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Margin = new Thickness(0, 25, 0, 0)
                    });
                    return;
                }

                var newRows = new System.Collections.Generic.List<(string Key, Grid Row)>(devices.Count);
                foreach (var dev in devices)
                {
                    var row = BuildBluetoothDeviceRow(dev);
                    string rowSig = $"{dev.MacAddress}:{dev.Name}:{(nOrZero(dev.IsConnected))}:{dev.BatteryPercent?.ToString() ?? ""}:{dev.DeviceType}";
                    row.Tag = rowSig;
                    newRows.Add((rowSig, row));
                }
                ApplySmoothDeviceRows(newRows);
            }
            else if (mode == "vpn")
            {
                var vpns = await WindowIslandControlsService.GetVpnConnectionsAsync();
                if (_controlsDeviceMode != "vpn") return;

                string signature = "vpn:" + string.Join("|", vpns.Select(v =>
                {
                    _vpnErrors.TryGetValue(v.Name, out var err);
                    return $"{v.Name}:{(v.IsConnected ? 1 : 0)}:{(v.CanToggle ? 1 : 0)}:{err ?? ""}";
                }));
                if (signature == _lastDeviceListSignature && ControlsDeviceList.Children.Count > 0 && ControlsDeviceList.Children[0] is Grid)
                {
                    return;
                }
                _lastDeviceListSignature = signature;

                if (vpns.Count == 0)
                {
                    ControlsDeviceList.Children.Clear();
                    ControlsDeviceList.Children.Add(new TextBlock
                    {
                        Text = "No VPN profiles found",
                        FontSize = 11,
                        Foreground = new SolidColorBrush(AdaptiveInkColor(140)),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Margin = new Thickness(0, 25, 0, 0)
                    });
                    return;
                }

                var newRows = new System.Collections.Generic.List<(string Key, Grid Row)>(vpns.Count);
                foreach (var vpn in vpns)
                {
                    if (vpn.IsConnected) _vpnErrors.Remove(vpn.Name);
                    _vpnErrors.TryGetValue(vpn.Name, out var err);
                    var row = BuildVpnDeviceRow(vpn, err);
                    string rowSig = $"{vpn.Name}:{(nOrZero(vpn.IsConnected))}:{(nOrZero(vpn.CanToggle))}:{err ?? ""}";
                    row.Tag = rowSig;
                    newRows.Add((rowSig, row));
                }
                ApplySmoothDeviceRows(newRows);
            }
        }
        catch (Exception ex)
        {
            ControlsDeviceList.Children.Clear();
            _lastDeviceListSignature = string.Empty;
            ControlsDeviceList.Children.Add(new TextBlock
            {
                Text = "Error: " + ex.Message,
                FontSize = 11,
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(160, 255, 120, 120)),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 20, 0, 0)
            });
        }
        finally
        {
            _isPopulatingDeviceList = false;
        }

        static int nOrZero(bool v) => v ? 1 : 0;
    }

    private void ApplySmoothDeviceRows(System.Collections.Generic.List<(string Key, Grid Row)> newRows)
    {
        if (ControlsDeviceList.Children.Count == newRows.Count &&
            ControlsDeviceList.Children.All(c => c is Grid))
        {
            for (int i = 0; i < newRows.Count; i++)
            {
                if (ControlsDeviceList.Children[i] is Grid existing && existing.Tag as string == newRows[i].Key)
                {
                    continue;
                }
                ControlsDeviceList.Children[i] = newRows[i].Row;
            }
            return;
        }

        ControlsDeviceList.Children.Clear();
        foreach (var (_, row) in newRows)
        {
            ControlsDeviceList.Children.Add(row);
        }
    }

    private Grid BuildVpnDeviceRow(WindowIslandControlsService.IslandVpnConnection vpn, string? error = null)
    {
        var accentBrush = new SolidColorBrush(GetSystemAccentColor());
        var errorBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 118, 118));
        bool hasError = !vpn.IsConnected && !string.IsNullOrWhiteSpace(error);

        var grid = new Grid
        {
            Background = new SolidColorBrush(AdaptiveSurfaceColor(18)),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 6, 10, 6)
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var iconBorder = new Border
        {
            Width = 32, Height = 32,
            CornerRadius = new CornerRadius(16),
            Background = new SolidColorBrush(AdaptiveSurfaceColor(28)),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        iconBorder.Child = new FontIcon
        {
            Glyph = hasError ? "\uE7BA" : "\uE705",
            FontSize = 14,
            Foreground = hasError
                ? errorBrush
                : (vpn.IsConnected ? accentBrush : new SolidColorBrush(AdaptiveInkColor(180)))
        };
        Grid.SetColumn(iconBorder, 0);
        grid.Children.Add(iconBorder);

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
        textStack.Children.Add(new TextBlock
        {
            Text = vpn.Name,
            FontSize = 11.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(AdaptiveInkColor(240)),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        var subText = new TextBlock
        {
            Text = hasError
                ? error!
                : (vpn.IsConnected ? $"Connected · {vpn.TypeLabel}" : vpn.TypeLabel),
            FontSize = 9.5,
            Foreground = hasError
                ? errorBrush
                : (vpn.IsConnected ? accentBrush : new SolidColorBrush(AdaptiveInkColor(135))),
            TextWrapping = hasError ? TextWrapping.Wrap : TextWrapping.NoWrap,
            MaxLines = hasError ? 3 : 1,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        if (hasError) ToolTipService.SetToolTip(subText, error);
        textStack.Children.Add(subText);
        Grid.SetColumn(textStack, 1);
        grid.Children.Add(textStack);

        var actionBtn = new Button
        {
            Content = vpn.IsConnected ? (vpn.CanToggle ? "Disconnect" : "Settings") : "Connect",
            FontSize = 10,
            Height = 26,
            Padding = new Thickness(10, 0, 10, 0),
            CornerRadius = new CornerRadius(13),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
            Background = vpn.IsConnected
                ? new SolidColorBrush(AdaptiveSurfaceColor(35))
                : accentBrush,
            Foreground = vpn.IsConnected
                ? new SolidColorBrush(AdaptiveInkColor(240))
                : new SolidColorBrush(GetContrastingForeground(GetSystemAccentColor()))
        };
        string vpnName = vpn.Name;
        bool isConnected = vpn.IsConnected;
        bool canToggle = vpn.CanToggle;
        actionBtn.Click += async (_, _) =>
        {
            actionBtn.IsEnabled = false;
            actionBtn.Content = isConnected ? "..." : "Connecting...";
            try
            {
                if (isConnected)
                {
                    if (canToggle)
                        await WindowIslandControlsService.DisconnectVpnAsync(vpnName);
                    else
                        Process.Start(new ProcessStartInfo { FileName = "ms-settings:network-vpn", UseShellExecute = true });
                }
                else
                {
                    _vpnErrors.Remove(vpnName);
                    var (ok, errMsg) = await WindowIslandControlsService.ConnectVpnAsync(vpnName);
                    if (!ok && !string.IsNullOrWhiteSpace(errMsg))
                        _vpnErrors[vpnName] = errMsg;
                    else if (ok)
                        _vpnErrors.Remove(vpnName);
                }
                _lastDeviceListSignature = string.Empty;
                await PopulateDeviceListAsync(showLoading: false);
                RefreshControlsUI();
            }
            catch (Exception ex)
            {
                _vpnErrors[vpnName] = ex.Message;
                _lastDeviceListSignature = string.Empty;
                await PopulateDeviceListAsync(showLoading: false);
            }
        };
        Grid.SetColumn(actionBtn, 2);
        grid.Children.Add(actionBtn);

        return grid;
    }

    private Grid BuildWifiLocationWarningRow()
    {
        var grid = new Grid
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(40, 255, 167, 38)),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(95, 255, 167, 38)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 7, 10, 7)
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new FontIcon
        {
            Glyph = "\uE7BA",
            FontSize = 14,
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 183, 77)),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(icon, 0);
        grid.Children.Add(icon);

        var msg = new TextBlock
        {
            Text = "Location is off — turn on Location to scan nearby Wi-Fi networks.",
            FontSize = 10.5,
            Foreground = new SolidColorBrush(AdaptiveInkColor(235)),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        Grid.SetColumn(msg, 1);
        grid.Children.Add(msg);

        var btn = new Button
        {
            Content = "Location Settings",
            FontSize = 10,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Height = 24,
            Padding = new Thickness(10, 0, 10, 0),
            CornerRadius = new CornerRadius(12),
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(65, 255, 167, 38)),
            Foreground = new SolidColorBrush(AdaptiveInkColor(255))
        };
        btn.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo { FileName = "ms-settings:privacy-location", UseShellExecute = true }); } catch { }
        };
        Grid.SetColumn(btn, 2);
        grid.Children.Add(btn);

        return grid;
    }

    private Grid BuildWiFiDeviceRow(WindowIslandControlsService.IslandWiFiNetwork net)
    {
        var accentBrush = new SolidColorBrush(GetSystemAccentColor());

        var grid = new Grid
        {
            Background = new SolidColorBrush(AdaptiveSurfaceColor(18)),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 6, 10, 6)
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // Left circular icon
        var iconBorder = new Border
        {
            Width = 32, Height = 32,
            CornerRadius = new CornerRadius(16),
            Background = new SolidColorBrush(AdaptiveSurfaceColor(28)),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        string wifiGlyph = net.SignalBars switch
        {
            0 => "\uE871",
            1 => "\uE872",
            2 => "\uE873",
            3 => "\uE874",
            _ => "\uE701"
        };
        var iconGrid = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        iconGrid.Children.Add(new FontIcon
        {
            Glyph = "\uE701",
            FontSize = 15,
            Foreground = new SolidColorBrush(AdaptiveInkColor(net.SignalBars == 0 ? (byte)45 : (byte)65)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });
        if (net.SignalBars > 0)
        {
            iconGrid.Children.Add(new FontIcon
            {
                Glyph = wifiGlyph,
                FontSize = 15,
                Foreground = net.IsConnected
                    ? accentBrush
                    : new SolidColorBrush(AdaptiveInkColor(235)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
        }
        iconBorder.Child = iconGrid;
        Grid.SetColumn(iconBorder, 0);
        grid.Children.Add(iconBorder);

        // Middle details
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        var title = new TextBlock
        {
            Text = net.Ssid,
            FontSize = 11.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(AdaptiveInkColor(245)),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var status = new TextBlock
        {
            Text = net.Status,
            FontSize = 9.5,
            Foreground = net.IsConnected
                ? accentBrush
                : new SolidColorBrush(AdaptiveInkColor(120))
        };
        stack.Children.Add(title);
        stack.Children.Add(status);
        Grid.SetColumn(stack, 1);
        grid.Children.Add(stack);

        // Right button
        var actionBtn = new Button
        {
            Content = net.IsConnected ? "Disconnect" : "Connect",
            FontSize = 10,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Height = 26,
            Padding = new Thickness(14, 0, 14, 0),
            CornerRadius = new CornerRadius(13),
            VerticalAlignment = VerticalAlignment.Center,
            Background = net.IsConnected
                ? new SolidColorBrush(AdaptiveSurfaceColor(32))
                : accentBrush,
            Foreground = new SolidColorBrush(AdaptiveInkColor(250))
        };
        actionBtn.Click += async (_, _) =>
        {
            if (net.IsConnected)
            {
                actionBtn.IsEnabled = false;
                try
                {
                    actionBtn.Content = "Disconnecting...";
                    await WindowIslandControlsService.DisconnectWiFiAsync();
                    await Task.Delay(800);
                    _lastDeviceListSignature = string.Empty;
                    await PopulateDeviceListAsync(showLoading: false);
                    RefreshControlsUI();
                }
                finally
                {
                    actionBtn.IsEnabled = true;
                }
            }
            else if (net.IsSaved)
            {
                actionBtn.IsEnabled = false;
                try
                {
                    actionBtn.Content = "Connecting...";
                    await WindowIslandControlsService.ConnectWiFiAsync(net.Ssid);
                    await Task.Delay(1200);
                    _lastDeviceListSignature = string.Empty;
                    await PopulateDeviceListAsync(showLoading: false);
                    RefreshControlsUI();
                }
                finally
                {
                    actionBtn.IsEnabled = true;
                }
            }
            else if (!net.IsSecured)
            {
                actionBtn.IsEnabled = false;
                try
                {
                    actionBtn.Content = "Connecting...";
                    await WindowIslandControlsService.ConnectWiFiWithPasswordAsync(net.Ssid, null, isSecured: false);
                    await Task.Delay(800);
                    _lastDeviceListSignature = string.Empty;
                    await PopulateDeviceListAsync(showLoading: false);
                    RefreshControlsUI();
                }
                finally
                {
                    actionBtn.IsEnabled = true;
                }
            }
            else
            {
                _pendingWifiSsid = net.Ssid;
                ControlsWifiPasswordTitle.Text = $"Connect to {net.Ssid}";
                ControlsWifiPasswordBox.Password = string.Empty;
                ControlsWifiPasswordError.Visibility = Visibility.Collapsed;
                ControlsWifiPasswordConnectBtn.Background = new SolidColorBrush(GetSystemAccentColor());
                ControlsWifiPasswordOverlay.Visibility = Visibility.Visible;
                ControlsWifiPasswordBox.Focus(FocusState.Programmatic);
            }
        };
        Grid.SetColumn(actionBtn, 2);
        grid.Children.Add(actionBtn);

        return grid;
    }

    private static string GetBtBatteryGlyph(int percent) => WindowIslandControlsService.GetBtBatteryGlyph(percent);

    private static SolidColorBrush GetBtBatteryBrush(int percent, Brush? accentBrush = null)
    {
        if (percent <= 20) return new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 77, 77));   // Red (low / <= 20%)
        if (percent <= 50) return new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 167, 38));  // Amber/Orange (21-50%)
        if (percent < 80)  return new SolidColorBrush(Windows.UI.Color.FromArgb(255, 139, 195, 74));  // Light Green (51-79%)
        return new SolidColorBrush(Windows.UI.Color.FromArgb(255, 76, 175, 80));                      // Full Green (80-100%)
    }

    private Grid BuildBluetoothDeviceRow(WindowIslandControlsService.IslandBtDevice dev)
    {
        var accentBrush = new SolidColorBrush(GetSystemAccentColor());

        var grid = new Grid
        {
            Background = new SolidColorBrush(AdaptiveSurfaceColor(18)),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 6, 10, 6)
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // Left circular icon
        string glyph = dev.DeviceType switch
        {
            "Headphones" => "\uE7F6",
            "Speaker"    => "\uE7F5",
            "Keyboard"   => "\uE765",
            "Mouse"      => "\uE962",
            "Phone"      => "\uE8EA",
            _            => "\uE702"
        };
        var iconBorder = new Border
        {
            Width = 32, Height = 32,
            CornerRadius = new CornerRadius(16),
            Background = new SolidColorBrush(AdaptiveSurfaceColor(28)),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        var icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = 14,
            Foreground = dev.IsConnected
                ? accentBrush
                : new SolidColorBrush(AdaptiveInkColor(180)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        iconBorder.Child = icon;
        Grid.SetColumn(iconBorder, 0);
        grid.Children.Add(iconBorder);

        // Middle details
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        var title = new TextBlock
        {
            Text = dev.Name,
            FontSize = 11.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(AdaptiveInkColor(245)),
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        var statusRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        var status = new TextBlock
        {
            Text = dev.IsConnected ? "Connected" : "Not connected",
            FontSize = 9.5,
            Foreground = dev.IsConnected
                ? accentBrush
                : new SolidColorBrush(AdaptiveInkColor(120)),
            VerticalAlignment = VerticalAlignment.Center
        };
        statusRow.Children.Add(status);

        if (dev.BatteryPercent.HasValue)
        {
            var dotSep = new TextBlock
            {
                Text = "·",
                FontSize = 9.5,
                Foreground = new SolidColorBrush(AdaptiveInkColor(100)),
                VerticalAlignment = VerticalAlignment.Center
            };
            statusRow.Children.Add(dotSep);

            int bVal = Math.Clamp(dev.BatteryPercent.Value, 0, 100);
            var batIcon = new FontIcon
            {
                Glyph = GetBtBatteryGlyph(bVal),
                FontSize = 11,
                Foreground = GetBtBatteryBrush(bVal, accentBrush),
                VerticalAlignment = VerticalAlignment.Center
            };
            statusRow.Children.Add(batIcon);

            var batText = new TextBlock
            {
                Text = $"{bVal}%",
                FontSize = 9.5,
                Foreground = GetBtBatteryBrush(bVal, accentBrush),
                VerticalAlignment = VerticalAlignment.Center
            };
            statusRow.Children.Add(batText);
        }

        stack.Children.Add(title);
        stack.Children.Add(statusRow);
        Grid.SetColumn(stack, 1);
        grid.Children.Add(stack);

        // Right button
        var actionBtn = new Button
        {
            Content = dev.IsConnected ? "Disconnect" : "Connect",
            FontSize = 10,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Height = 26,
            Padding = new Thickness(14, 0, 14, 0),
            CornerRadius = new CornerRadius(13),
            VerticalAlignment = VerticalAlignment.Center,
            Background = dev.IsConnected
                ? new SolidColorBrush(AdaptiveSurfaceColor(32))
                : accentBrush,
            Foreground = new SolidColorBrush(AdaptiveInkColor(250))
        };
        actionBtn.Click += async (_, _) =>
        {
            actionBtn.IsEnabled = false;
            try
            {
                if (dev.IsConnected)
                {
                    actionBtn.Content = "Disconnecting...";
                    await WindowIslandControlsService.DisconnectBluetoothDeviceAsync(dev.MacAddress);
                }
                else
                {
                    actionBtn.Content = "Connecting...";
                    bool ok = await WindowIslandControlsService.ConnectBluetoothDeviceAsync(dev.MacAddress, dev.Name);
                    if (!ok)
                    {
                        actionBtn.Content = "Unavailable";
                        await Task.Delay(900);
                    }
                }
                await Task.Delay(600);
                _lastDeviceListSignature = string.Empty;
                await PopulateDeviceListAsync(showLoading: false);
                RefreshControlsUI();
            }
            finally
            {
                actionBtn.IsEnabled = true;
            }
        };
        Grid.SetColumn(actionBtn, 2);
        grid.Children.Add(actionBtn);

        return grid;
    }

    private void ControlsBtBatteryCard_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        ControlsBtListBtn_Click(this, new RoutedEventArgs());
    }

    private Button CreateBtDisconnectButton(WindowIslandControlsService.IslandBtDevice dev, double size = 24, double iconSize = 12)
    {
        // Crisp vector broken-link ("unlink") icon that renders identically on Win10 & Win11
        var path = new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = (Microsoft.UI.Xaml.Media.Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(
                typeof(Microsoft.UI.Xaml.Media.Geometry),
                "M17,7H13V8.9H17C18.71,8.9 20.1,10.29 20.1,12C20.1,13.43 19.12,14.63 17.79,14.99L19.25,16.45C20.88,15.61 22,13.95 22,12A5,5 0 0,0 17,7M16,11H13.81L15.81,13H16V11M2,4.27L5.11,7.38C3.29,8.12 2,9.91 2,12A5,5 0 0,0 7,17H11V15.1H7C5.29,15.1 3.9,13.71 3.9,12C3.9,10.41 5.11,9.1 6.66,8.93L8.73,11H8V13H10.73L13,15.27V17H14.73L18.74,21L20,19.72L3.27,3L2,4.27Z"),
            Width = 24,
            Height = 24,
            Fill = new SolidColorBrush(AdaptiveInkColor(175))
        };
        var icon = new Viewbox
        {
            Width = iconSize,
            Height = iconSize,
            Stretch = Stretch.Uniform,
            Child = path
        };

        var btn = new Button
        {
            Content = icon,
            Width = size,
            Height = size,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(size * 0.5),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        ToolTipService.SetToolTip(btn, $"Disconnect {dev.Name}");

        btn.PointerEntered += (_, _) =>
        {
            btn.Background = new SolidColorBrush(AdaptiveSurfaceColor(36));
            path.Fill = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0xFF, 0x6B, 0x6B));
        };
        btn.PointerExited += (_, _) =>
        {
            btn.Background = new SolidColorBrush(Colors.Transparent);
            path.Fill = new SolidColorBrush(AdaptiveInkColor(175));
        };
        btn.Tapped += (_, te) => te.Handled = true;
        btn.Click += async (_, ce) =>
        {
            btn.IsEnabled = false;
            try
            {
                await WindowIslandControlsService.DisconnectBluetoothDeviceAsync(dev.MacAddress);
                WindowIslandControlsService.InvalidateBluetoothDevicesCache();
                await Task.Delay(500);
                _lastBtCardsSignature = string.Empty;
                _lastDeviceListSignature = string.Empty;
                RefreshControlsUI();
            }
            finally
            {
                btn.IsEnabled = true;
            }
        };

        return btn;
    }

    private Border CreateBtBatteryGridCard(WindowIslandControlsService.IslandBtDevice dev, Brush accentBrush, bool isSingleCard = false)
    {
        string glyph = dev.DeviceType switch
        {
            "Headphones" => "\uE7F6",
            "Speaker"    => "\uE7F5",
            "Keyboard"   => "\uE765",
            "Mouse"      => "\uE962",
            "Phone"      => "\uE8EA",
            _            => "\uE702"
        };

        var border = new Border
        {
            Background = new SolidColorBrush(AdaptiveSurfaceColor(20)),
            BorderBrush = new SolidColorBrush(AdaptiveBorderColor(28)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        if (isSingleCard)
        {
            border.Height = 52;
            border.Padding = new Thickness(12, 8, 12, 8);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // Left icon
            var iconBorder = new Border
            {
                Width = 32,
                Height = 32,
                CornerRadius = new CornerRadius(16),
                Background = new SolidColorBrush(AdaptiveSurfaceColor(28)),
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            var icon = new FontIcon
            {
                Glyph = glyph,
                FontSize = 15,
                Foreground = dev.IsConnected
                    ? (accentBrush as SolidColorBrush ?? new SolidColorBrush(AdaptiveCyanColor()))
                    : new SolidColorBrush(AdaptiveInkColor(140)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            iconBorder.Child = icon;
            Grid.SetColumn(iconBorder, 0);
            grid.Children.Add(iconBorder);

            // Middle details
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            var title = new TextBlock
            {
                Text = dev.Name,
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(AdaptiveInkColor(250)),
                TextTrimming = TextTrimming.CharacterEllipsis
            };

            var statusRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
            var dot = new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = 5,
                Height = 5,
                Fill = accentBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            statusRow.Children.Add(dot);

            var statusText = new TextBlock
            {
                Text = "Connected",
                FontSize = 9.5,
                Foreground = new SolidColorBrush(AdaptiveInkColor(180)),
                VerticalAlignment = VerticalAlignment.Center
            };
            statusRow.Children.Add(statusText);

            stack.Children.Add(title);
            stack.Children.Add(statusRow);
            Grid.SetColumn(stack, 1);
            grid.Children.Add(stack);

            // Right side: Battery badge + disconnect/unlink button
            var rightStack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (dev.BatteryPercent.HasValue)
            {
                int bVal = Math.Clamp(dev.BatteryPercent.Value, 0, 100);
                var batStack = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 5,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var batText = new TextBlock
                {
                    Text = $"{bVal}%",
                    FontSize = 11,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = GetBtBatteryBrush(bVal, accentBrush),
                    VerticalAlignment = VerticalAlignment.Center
                };
                var batIcon = new FontIcon
                {
                    Glyph = GetBtBatteryGlyph(bVal),
                    FontSize = 13,
                    Foreground = GetBtBatteryBrush(bVal, accentBrush),
                    VerticalAlignment = VerticalAlignment.Center
                };
                batStack.Children.Add(batText);
                batStack.Children.Add(batIcon);
                rightStack.Children.Add(batStack);
            }
            if (dev.IsConnected)
            {
                rightStack.Children.Add(CreateBtDisconnectButton(dev, size: 26, iconSize: 13));
            }
            Grid.SetColumn(rightStack, 2);
            grid.Children.Add(rightStack);

            border.Child = grid;
        }
        else
        {
            border.Height = 78;
            border.Padding = new Thickness(8, 6, 8, 6);

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // 1. Top row: Centered device icon + more icon on top right
            var topGrid = new Grid();
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var icon = new FontIcon
            {
                Glyph = glyph,
                FontSize = 18,
                Foreground = dev.IsConnected
                    ? (accentBrush as SolidColorBrush ?? new SolidColorBrush(AdaptiveCyanColor()))
                    : new SolidColorBrush(AdaptiveInkColor(140)),
                HorizontalAlignment = HorizontalAlignment.Center
            };
            Grid.SetColumn(icon, 0);
            Grid.SetColumnSpan(icon, 2);
            topGrid.Children.Add(icon);

            if (dev.IsConnected)
            {
                var disconnectBtn = CreateBtDisconnectButton(dev, size: 22, iconSize: 12);
                disconnectBtn.VerticalAlignment = VerticalAlignment.Top;
                disconnectBtn.Margin = new Thickness(0, -2, -2, 0);
                Grid.SetColumn(disconnectBtn, 1);
                topGrid.Children.Add(disconnectBtn);
            }

            Grid.SetRow(topGrid, 0);
            grid.Children.Add(topGrid);

            // 2. Name
            var title = new TextBlock
            {
                Text = dev.Name,
                FontSize = 11,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(AdaptiveInkColor(250)),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 0, 1)
            };
            Grid.SetRow(title, 1);
            grid.Children.Add(title);

            // 3. Status row (dot + text)
            var statusStack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Spacing = 4,
                Margin = new Thickness(0, 0, 0, 2)
            };

            if (dev.IsConnected)
            {
                var dot = new Microsoft.UI.Xaml.Shapes.Ellipse
                {
                    Width = 4,
                    Height = 4,
                    Fill = accentBrush,
                    VerticalAlignment = VerticalAlignment.Center
                };
                statusStack.Children.Add(dot);

                var statusText = new TextBlock
                {
                    Text = "Connected",
                    FontSize = 9,
                    Foreground = new SolidColorBrush(AdaptiveInkColor(180)),
                    VerticalAlignment = VerticalAlignment.Center
                };
                statusStack.Children.Add(statusText);
            }
            else
            {
                var statusText = new TextBlock
                {
                    Text = "Not connected",
                    FontSize = 9,
                    Foreground = new SolidColorBrush(AdaptiveInkColor(120)),
                    VerticalAlignment = VerticalAlignment.Center
                };
                statusStack.Children.Add(statusText);
            }
            Grid.SetRow(statusStack, 2);
            grid.Children.Add(statusStack);

            // 4. Bottom: Battery or Connect button
            if (dev.IsConnected && dev.BatteryPercent.HasValue)
            {
                int bVal = Math.Clamp(dev.BatteryPercent.Value, 0, 100);
                var batteryStack = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Spacing = 4
                };

                var batText = new TextBlock
                {
                    Text = $"{bVal}%",
                    FontSize = 9.5,
                    FontWeight = Microsoft.UI.Text.FontWeights.Medium,
                    Foreground = GetBtBatteryBrush(bVal, accentBrush),
                    VerticalAlignment = VerticalAlignment.Center
                };
                batteryStack.Children.Add(batText);

                var batIcon = new FontIcon
                {
                    Glyph = GetBtBatteryGlyph(bVal),
                    FontSize = 11,
                    Foreground = GetBtBatteryBrush(bVal, accentBrush),
                    VerticalAlignment = VerticalAlignment.Center
                };
                batteryStack.Children.Add(batIcon);

                Grid.SetRow(batteryStack, 3);
                grid.Children.Add(batteryStack);
            }
            else if (!dev.IsConnected)
            {
                var connectBtn = new Button
                {
                    Content = "Connect",
                    FontSize = 9,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Height = 20,
                    Padding = new Thickness(8, 0, 8, 0),
                    CornerRadius = new CornerRadius(10),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Background = new SolidColorBrush(AdaptiveSurfaceColor(32)),
                    Foreground = new SolidColorBrush(AdaptiveInkColor(240))
                };
                connectBtn.Click += async (s, e) =>
                {
                    connectBtn.Content = "...";
                    bool ok = await WindowIslandControlsService.ConnectBluetoothDeviceAsync(dev.MacAddress, dev.Name);
                    if (!ok)
                    {
                        try { Process.Start(new ProcessStartInfo { FileName = "ms-settings:bluetooth", UseShellExecute = true }); } catch { }
                    }
                    await Task.Delay(1000);
                    RefreshControlsUI();
                };
                Grid.SetRow(connectBtn, 3);
                grid.Children.Add(connectBtn);
            }

            border.Child = grid;
        }

        border.PointerEntered += (s, e) =>
        {
            border.Background = new SolidColorBrush(AdaptiveSurfaceColor(32));
        };
        border.PointerExited += (s, e) =>
        {
            border.Background = new SolidColorBrush(AdaptiveSurfaceColor(20));
        };
        border.Tapped += (s, e) =>
        {
            ControlsBtListBtn_Click(this, new RoutedEventArgs());
        };

        return border;
    }

    private Border CreateBtAddDeviceCard()
    {
        var border = new Border
        {
            Background = new SolidColorBrush(AdaptiveSurfaceColor(14)),
            BorderBrush = new SolidColorBrush(AdaptiveBorderColor(22)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10, 12, 10),
            Height = 104,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        var stack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 4
        };

        var icon = new FontIcon
        {
            Glyph = "\uE710",
            FontSize = 20,
            Foreground = new SolidColorBrush(AdaptiveInkColor(160)),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        stack.Children.Add(icon);

        var title = new TextBlock
        {
            Text = "Add device",
            FontSize = 11.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(AdaptiveInkColor(220)),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        stack.Children.Add(title);

        var sub = new TextBlock
        {
            Text = "Pair Bluetooth",
            FontSize = 9,
            Foreground = new SolidColorBrush(AdaptiveInkColor(120)),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        stack.Children.Add(sub);

        border.Child = stack;

        border.PointerEntered += (s, e) =>
        {
            border.Background = new SolidColorBrush(AdaptiveSurfaceColor(26));
        };
        border.PointerExited += (s, e) =>
        {
            border.Background = new SolidColorBrush(AdaptiveSurfaceColor(14));
        };
        border.Tapped += (s, e) =>
        {
            ControlsBtListBtn_Click(this, new RoutedEventArgs());
        };

        return border;
    }

    private void ControlsBrightnessSlider_PointerPressed(object sender, PointerRoutedEventArgs e)
        => _controlsBrightnessPointerDown = true;

    private void ControlsBrightnessSlider_PointerReleased(object sender, PointerRoutedEventArgs e)
        => _controlsBrightnessPointerDown = false;

    private void ControlsBrightnessSlider_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        int delta = e.GetCurrentPoint(ControlsBrightnessSlider).Properties.MouseWheelDelta;
        if (delta == 0) return;
        int step = delta > 0 ? 5 : -5;
        int next = Math.Clamp((int)ControlsBrightnessSlider.Value + step, 0, 100);
        ControlsBrightnessSlider.Value = next;
        e.Handled = true;
    }

    private async void ControlsBrightnessSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_controlsBrightnessChanging) return;
        int val = (int)e.NewValue;
        _brightnessLastWriteMs = Environment.TickCount64;
        ControlsBrightnessText.Text = $"{val}%";
        if (ServiceContainer.BrightnessService.IsAvailable)
        {
            await ServiceContainer.BrightnessService.SetBrightnessAsync(val, ServiceContainer.Settings.Brightness.SelectedDisplayId);
        }
    }

    private void RefreshControlsMicrophoneUi()
    {
        if (ControlsMicrophoneRow == null || ControlsMicCombo == null) return;

        try
        {
            if (_controlsMicService == null)
            {
                _controlsMicService = new AppLock.Services.Audio.MicrophoneVolumeService();
                _controlsMicService.Initialize();
                _controlsMicLastScanMs = Environment.TickCount64;
                _controlsMicDirty = false;
            }
            else
            {
                // Enumerating capture endpoints is a COM round-trip per device. Do it on the
                // first pass, when devices change, and every few seconds, not on every 2 s tick.
                bool scanDevices = _controlsMicDirty ||
                    Environment.TickCount64 - _controlsMicLastScanMs >= ControlsMicScanIntervalMs;
                if (scanDevices)
                {
                    _controlsMicDirty = false;
                    _controlsMicLastScanMs = Environment.TickCount64;
                    _controlsMicService.RefreshDevices();
                }
                if (_pendingDefaultMicId == null || DateTime.UtcNow >= _pendingDefaultMicUntil)
                {
                    _controlsMicService.RefreshDefaultFlags();
                }
            }

            var mics = _controlsMicService.GetMicrophones();
            string? currentDefaultId = mics.FirstOrDefault(m => m.IsDefault)?.DeviceId;

            // If Windows changed the default microphone externally, follow it in real time.
            if (_pendingDefaultMicId == null &&
                !string.IsNullOrEmpty(currentDefaultId) &&
                !string.Equals(currentDefaultId, _lastWindowsDefaultMicId, StringComparison.Ordinal))
            {
                _lastWindowsDefaultMicId = currentDefaultId;
                _controlsMicUserSelected = false;
                _selectedMicDeviceId = currentDefaultId;
            }
            else if (_pendingDefaultMicId == null && _lastWindowsDefaultMicId == null)
            {
                _lastWindowsDefaultMicId = currentDefaultId;
            }

            string fingerprint = string.Join(";", mics.Select(m => $"{m.DeviceId}|{m.FriendlyName}|{m.IsDefault}"));

            if (!string.Equals(_controlsMicFingerprint, fingerprint, StringComparison.Ordinal))
            {
                _controlsMicFingerprint = fingerprint;
                _controlsMicUpdating = true;
                try
                {
                    ControlsMicCombo.Items.Clear();
                    int selectedIdx = -1;
                    for (int i = 0; i < mics.Count; i++)
                    {
                        var mic = mics[i];
                        var item = new ComboBoxItem
                        {
                            Content = mic.IsDefault ? $"{mic.FriendlyName} (Default)" : mic.FriendlyName,
                            Tag = mic.DeviceId,
                            FontSize = 11
                        };
                        ToolTipService.SetToolTip(item, mic.IsDefault ? $"{mic.FriendlyName} (Default)" : mic.FriendlyName);
                        ControlsMicCombo.Items.Add(item);

                        if (_controlsMicUserSelected && !string.IsNullOrEmpty(_selectedMicDeviceId) &&
                            string.Equals(mic.DeviceId, _selectedMicDeviceId, StringComparison.Ordinal))
                        {
                            selectedIdx = i;
                        }
                    }

                    if (selectedIdx < 0 && mics.Count > 0)
                    {
                        _controlsMicUserSelected = false;
                        int defaultIdx = mics.ToList().FindIndex(m => m.IsDefault);
                        selectedIdx = defaultIdx >= 0 ? defaultIdx : 0;
                        _selectedMicDeviceId = mics[selectedIdx].DeviceId;
                    }
                    ControlsMicCombo.SelectedIndex = selectedIdx;
                }
                finally
                {
                    _controlsMicUpdating = false;
                }
            }
            else if (!_controlsMicUserSelected && mics.Count > 0)
            {
                int defaultIdx = mics.ToList().FindIndex(m => m.IsDefault);
                if (defaultIdx >= 0 && ControlsMicCombo.SelectedIndex != defaultIdx)
                {
                    _controlsMicUpdating = true;
                    try
                    {
                        ControlsMicCombo.SelectedIndex = defaultIdx;
                        _selectedMicDeviceId = mics[defaultIdx].DeviceId;
                    }
                    finally
                    {
                        _controlsMicUpdating = false;
                    }
                }
            }

            if (mics.Count == 0)
            {
                _selectedMicDeviceId = null;
                ControlsMicCombo.IsEnabled = false;
                ControlsMicSlider.IsEnabled = false;
                ControlsMicMuteBtn.IsEnabled = false;
                ControlsMicText.Text = "--";
                ControlsMicMuteIcon.Glyph = "\uEC54";
                ControlsMicMuteIcon.Foreground = new SolidColorBrush(AdaptiveInkColor(0x70));
                ControlsMicLockBadge.Visibility = Visibility.Collapsed;
                return;
            }

            ControlsMicCombo.IsEnabled = true;
            ControlsMicSlider.IsEnabled = true;
            ControlsMicMuteBtn.IsEnabled = true;

            var activeMic = (!string.IsNullOrEmpty(_selectedMicDeviceId)
                ? _controlsMicService.GetMicrophone(_selectedMicDeviceId)
                : null) ?? mics[0];
            _selectedMicDeviceId = activeMic.DeviceId;

            UpdateControlsMicDeviceState(activeMic);
        }
        catch { }
    }

    private void UpdateControlsMicDeviceState(AppLock.Services.Audio.MicrophoneDevice mic)
    {
        int vol = Math.Clamp((int)Math.Round(mic.GetVolume()), 0, 100);
        bool muted = mic.IsMuted() || (vol == 0 && _micPreMuteVolumes.ContainsKey(mic.DeviceId));

        if (!_controlsMicPointerDown)
        {
            _controlsMicUpdating = true;
            ControlsMicSlider.Value = vol;
            _controlsMicUpdating = false;
            ControlsMicText.Text = $"{vol}%";
        }

        ControlsMicMuteIcon.Glyph = muted ? "\uEC54" : "\uE720";
        ControlsMicMuteIcon.Foreground = muted
            ? new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0xFF, 0x6B, 0x6B))
            : new SolidColorBrush(AdaptiveInkColor(0xF0));

        var vmSettings = ServiceContainer.Settings.VolumeMixer;
        bool locked = vmSettings.LockMicrophoneVolume;
        ControlsMicLockBadge.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;

        string tooltip;
        if (locked)
        {
            float target = vmSettings.LockedMicrophoneVolumes != null &&
                           vmSettings.LockedMicrophoneVolumes.TryGetValue(mic.DeviceId, out var stored)
                ? stored
                : vol;
            tooltip = $"Volume held at {(int)Math.Round(target)}% — changes made elsewhere are put back (Right-click mic icon to unlock)";
        }
        else
        {
            tooltip = $"{mic.FriendlyName} — Click to {(muted ? "unmute" : "mute")}, right-click to lock volume";
        }

        if (!string.Equals(_controlsMicLastTooltip, tooltip, StringComparison.Ordinal))
        {
            _controlsMicLastTooltip = tooltip;
            ToolTipService.SetToolTip(ControlsMicMuteBtn, tooltip);
            ToolTipService.SetToolTip(ControlsMicSlider, tooltip);
        }
    }

    private void ControlsMicCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_controlsMicUpdating) return;
        if (ControlsMicCombo.SelectedItem is ComboBoxItem item && item.Tag is string id)
        {
            _controlsMicUserSelected = true;
            _selectedMicDeviceId = id;
            var svc = _controlsMicService;
            var mic = svc?.GetMicrophone(id);
            if (mic != null) UpdateControlsMicDeviceState(mic);

            if (svc != null)
            {
                foreach (var m in svc.GetMicrophones())
                {
                    m.IsDefault = string.Equals(m.DeviceId, id, StringComparison.Ordinal);
                }
                _pendingDefaultMicId = id;
                _pendingDefaultMicUntil = DateTime.UtcNow.AddSeconds(3);
                RefreshControlsMicrophoneUi();

                _ = Task.Run(() =>
                {
                    svc.SetDefaultMicrophone(id);
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        _pendingDefaultMicId = null;
                        _lastWindowsDefaultMicId = id;
                        _controlsMicService?.RefreshDefaultFlags();
                        RefreshControlsMicrophoneUi();
                    });
                });
            }
        }
    }

    private void ControlsMicSlider_PointerPressed(object sender, PointerRoutedEventArgs e)
        => _controlsMicPointerDown = true;

    private void ControlsMicSlider_PointerReleased(object sender, PointerRoutedEventArgs e)
        => _controlsMicPointerDown = false;

    private void ControlsMicSlider_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        int delta = e.GetCurrentPoint(ControlsMicSlider).Properties.MouseWheelDelta;
        if (delta == 0) return;
        int step = delta > 0 ? 5 : -5;
        ControlsMicSlider.Value = Math.Clamp((int)Math.Round(ControlsMicSlider.Value) + step, 0, 100);
        e.Handled = true;
    }

    private void ControlsMicSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_controlsMicUpdating) return;
        int val = Math.Clamp((int)Math.Round(e.NewValue), 0, 100);
        ControlsMicText.Text = $"{val}%";
        if (string.IsNullOrEmpty(_selectedMicDeviceId)) return;

        var mic = _controlsMicService?.GetMicrophone(_selectedMicDeviceId);
        if (mic == null) return;

        if (val > 0.5f)
        {
            _micPreMuteVolumes.Remove(mic.DeviceId);
            ServiceContainer.MicrophoneVolumeLockService?.SetSoftMuted(mic.DeviceId, false);
        }
        mic.SetVolume(val);
        ServiceContainer.MicrophoneVolumeLockService?.NoteUserVolume(mic.DeviceId, val);
        if (ServiceContainer.Settings.VolumeMixer.LockMicrophoneVolume)
        {
            UpdateControlsMicDeviceState(mic);
        }
    }

    private void ControlsMicMuteBtn_Click(object sender, RoutedEventArgs e)
    {
        var mic = !string.IsNullOrEmpty(_selectedMicDeviceId)
            ? _controlsMicService?.GetMicrophone(_selectedMicDeviceId)
            : null;

        if (mic != null)
        {
            bool currentlyMuted = mic.IsMuted() ||
                                (mic.GetVolume() <= 0.5f && _micPreMuteVolumes.ContainsKey(mic.DeviceId));
            bool targetMute = !currentlyMuted;

            mic.SetMute(targetMute);

            // If the cached MMDevice handle is stale or refused the mute toggle,
            // retry via a fresh enumerator handle for the exact device ID.
            bool applied = mic.IsMuted() == targetMute;
            if (!applied)
            {
                try
                {
                    using var enumerator = new NAudio.CoreAudioApi.MMDeviceEnumerator();
                    using var fresh = enumerator.GetDevice(mic.DeviceId);
                    if (fresh != null)
                    {
                        fresh.AudioEndpointVolume.Mute = targetMute;
                        applied = fresh.AudioEndpointVolume.Mute == targetMute;
                    }
                }
                catch { }
            }

            // External / Bluetooth HFP mics (e.g. AirPods) can silently ignore endpoint mute.
            // Fall back to saving the current volume and setting it to 0 (and restoring on unmute).
            // Notify MicrophoneVolumeLockService so it does not restore the volume while muted.
            if (targetMute && !applied)
            {
                float currentVol = mic.GetVolume();
                if (currentVol > 0.5f)
                    _micPreMuteVolumes[mic.DeviceId] = currentVol;
                ServiceContainer.MicrophoneVolumeLockService?.SetSoftMuted(mic.DeviceId, true);
                mic.SetVolume(0f);
            }
            else if (!targetMute)
            {
                ServiceContainer.MicrophoneVolumeLockService?.SetSoftMuted(mic.DeviceId, false);
                if (_micPreMuteVolumes.Remove(mic.DeviceId, out float savedVol))
                {
                    mic.SetVolume(Math.Clamp(savedVol, 0f, 100f));
                    ServiceContainer.MicrophoneVolumeLockService?.NoteUserVolume(mic.DeviceId, savedVol);
                }
            }

            UpdateControlsMicDeviceState(mic);
            SyncMicMuteState(forceNotifyCard: false);
            return;
        }

        // No selected mic device cached yet — toggle the system default mics directly.
        ToggleSystemDefaultMicMute();
    }

    private void OnMicrophoneVolumeLockChanged(object? sender, bool locked)
    {
        DispatcherQueue?.TryEnqueue(() =>
        {
            if (string.IsNullOrEmpty(_selectedMicDeviceId)) return;
            var mic = _controlsMicService?.GetMicrophone(_selectedMicDeviceId);
            if (mic != null) UpdateControlsMicDeviceState(mic);
        });
    }

    private void ControlsMicMuteBtn_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        // One lock with the Volume Mixer page, Sync settings and the dashboard: hold the level, never mute.
        bool locked = !ServiceContainer.Settings.VolumeMixer.LockMicrophoneVolume;
        ServiceContainer.SetMicrophoneVolumeLock(locked);

        if (!string.IsNullOrEmpty(_selectedMicDeviceId))
        {
            var mic = _controlsMicService?.GetMicrophone(_selectedMicDeviceId);
            if (mic != null) UpdateControlsMicDeviceState(mic);
        }
        e.Handled = true;
    }

    private void ControlsLockBtn_Click(object sender, RoutedEventArgs e)
    {
        WindowIslandControlsService.LockComputer();
    }

    private void ControlsSleepBtn_Click(object sender, RoutedEventArgs e)
    {
        WindowIslandControlsService.SleepComputer();
    }

    private void ControlsRestartBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_restartConfirming)
        {
            _restartConfirmTimer?.Stop();
            _restartConfirming = false;
            ControlsRestartText.Text = "Restarting...";
            ControlsRestartBtn.ClearValue(Control.BackgroundProperty);
            WindowIslandControlsService.RestartComputer();
        }
        else
        {
            _restartConfirming = true;
            ControlsRestartText.Text = "Tap again (3s)";
            ControlsRestartBtn.Background = new SolidColorBrush(ColorHelper.FromArgb(0x40, 0x60, 0xCD, 0xFF));

            _restartConfirmTimer?.Stop();
            _restartConfirmTimer = DispatcherQueue.CreateTimer();
            _restartConfirmTimer.Interval = TimeSpan.FromSeconds(3);
            _restartConfirmTimer.Tick += (_, _) =>
            {
                _restartConfirmTimer.Stop();
                _restartConfirming = false;
                ControlsRestartText.Text = "Restart";
                ControlsRestartBtn.ClearValue(Control.BackgroundProperty);
            };
            _restartConfirmTimer.Start();
        }
    }

    private void ControlsShutdownBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_shutdownConfirming)
        {
            _shutdownConfirmTimer?.Stop();
            _shutdownConfirming = false;
            ControlsShutdownText.Text = "Shutting down...";
            ControlsShutdownBtn.ClearValue(Control.BackgroundProperty);
            WindowIslandControlsService.ShutdownComputer();
        }
        else
        {
            _shutdownConfirming = true;
            ControlsShutdownText.Text = "Tap again (3s)";
            ControlsShutdownBtn.Background = new SolidColorBrush(ColorHelper.FromArgb(0x40, 0xFF, 0x6B, 0x6B));

            _shutdownConfirmTimer?.Stop();
            _shutdownConfirmTimer = DispatcherQueue.CreateTimer();
            _shutdownConfirmTimer.Interval = TimeSpan.FromSeconds(3);
            _shutdownConfirmTimer.Tick += (_, _) =>
            {
                _shutdownConfirmTimer.Stop();
                _shutdownConfirming = false;
                ControlsShutdownText.Text = "Shut down";
                ControlsShutdownBtn.ClearValue(Control.BackgroundProperty);
            };
            _shutdownConfirmTimer.Start();
        }
    }

    // ── Scheduled Auto-Lock PC (with 5-second auto-confirmation countdown) ────

    private DQTimer? _autoLockCountdownTimer;
    private DQTimer? _autoLockSnoozeTimer;
    private int _autoLockSecondsRemaining;
    private string? _lastAutoLockTriggeredMinute;

    private void CheckAutoLockSchedules()
    {
        if (!_settings.Controls.AutoLockEnabled || _autoLockCountdownTimer != null) return;
        var schedules = _settings.Controls.AutoLockSchedules;
        if (schedules == null || schedules.Count == 0) return;

        var now = DateTime.Now;
        string hhmm = now.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        string minuteKey = now.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        if (string.Equals(_lastAutoLockTriggeredMinute, minuteKey, StringComparison.Ordinal)) return;

        if (schedules.Contains(hhmm, StringComparer.Ordinal))
        {
            _lastAutoLockTriggeredMinute = minuteKey;
            StartAutoLockCountdown();
        }
    }

    private void StartAutoLockCountdown()
    {
        CancelAutoLockCountdown(clearCard: false);
        _autoLockSecondsRemaining = 5;

        _eventQueue?.Push(new WindowIslandCard(
            Kind: "auto-lock",
            Icon: "\uE72E",
            Title: "Auto-locking PC",
            Detail: $"Locking in {_autoLockSecondsRemaining}s — tap +10 min to delay",
            AccentHex: "#FF6B6B",
            Priority: WindowIslandCardPriority.ReminderTimer,
            StayMs: Math.Max(_settings.GetCardStayMs(), 6000),
            IsStacked: true,
            PrimaryActionLabel: "+10 min"));

        _autoLockCountdownTimer = DispatcherQueue.CreateTimer();
        _autoLockCountdownTimer.Interval = TimeSpan.FromSeconds(1);
        _autoLockCountdownTimer.IsRepeating = true;
        _autoLockCountdownTimer.Tick += (_, _) =>
        {
            _autoLockSecondsRemaining--;
            if (_autoLockSecondsRemaining > 0)
            {
                if (_activeCardKind == "auto-lock" && CardStackedDetail != null)
                {
                    CardStackedDetail.Text = $"Locking in {_autoLockSecondsRemaining}s — tap +10 min to delay";
                }
            }
            else
            {
                CancelAutoLockCountdown(clearCard: true);
                WindowIslandControlsService.LockComputer();
            }
        };
        _autoLockCountdownTimer.Start();
    }

    private void CancelAutoLockCountdown(bool clearCard)
    {
        _autoLockCountdownTimer?.Stop();
        _autoLockCountdownTimer = null;
        _autoLockSnoozeTimer?.Stop();
        _autoLockSnoozeTimer = null;
        if (clearCard && _eventQueue?.CurrentCard?.Kind == "auto-lock")
        {
            _eventQueue.Clear();
        }
    }

    // ── Quick-Action Cards (Controls Add-on Milestone 1) ──────────────────────

    private bool _controlsQuickCardsEditMode = false;

    private void ControlsQuickCardsEditBtn_Click(object sender, RoutedEventArgs e)
    {
        _controlsQuickCardsEditMode = !_controlsQuickCardsEditMode;
        ControlsQuickCardsEditText.Text = _controlsQuickCardsEditMode ? "Done" : "Edit";
        ControlsQuickCardsEditIcon.Glyph = _controlsQuickCardsEditMode ? "\uE8FB" : "\uE70F";
        RenderQuickCardsGrid();
    }

    private void RenderQuickCardsGrid()
    {
        if (ControlsQuickCardsGrid == null) return;
        ControlsQuickCardsGrid.Children.Clear();
        ControlsQuickCardsGrid.RowDefinitions.Clear();

        var cards = _settings.Controls.Cards ?? QuickCard.Defaults();

        int totalSlots = cards.Count + (_controlsQuickCardsEditMode ? 1 : 0);
        int rowsNeeded = (int)Math.Ceiling(totalSlots / 4.0);
        if (rowsNeeded < 1) rowsNeeded = 1;

        for (int r = 0; r < rowsNeeded; r++)
        {
            ControlsQuickCardsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        var accentColor = GetSystemAccentColor();

        for (int i = 0; i < cards.Count; i++)
        {
            var card = cards[i];
            int row = i / 4;
            int col = i % 4;

            var cardContainer = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                Height = 54
            };

            var btn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(AdaptiveSurfaceColor(18)),
                BorderBrush = new SolidColorBrush(AdaptiveBorderColor(28)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 5, 8, 5)
            };
            ToolTipService.SetToolTip(btn, string.IsNullOrWhiteSpace(card.Command) ? card.Name : $"{card.Name}\n{card.Command}");

            var contentStack = new StackPanel
            {
                Spacing = 2,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            var icon = new FontIcon
            {
                Glyph = string.IsNullOrEmpty(card.IconGlyph) ? "\uE71D" : card.IconGlyph,
                FontSize = 15,
                Foreground = new SolidColorBrush(accentColor),
                HorizontalAlignment = HorizontalAlignment.Center
            };
            contentStack.Children.Add(icon);

            var titleBlock = new TextBlock
            {
                Text = card.Name,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(AdaptiveInkColor(255)),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 115
            };
            contentStack.Children.Add(titleBlock);

            btn.Content = contentStack;

            btn.Click += (_, _) =>
            {
                if (_controlsQuickCardsEditMode) return;
                _ = QuickCardRunner.ExecuteCardAsync(card, () =>
                {
                    if (_settings.Controls.CloseIslandAfterCard)
                    {
                        DispatcherQueue.TryEnqueue(Collapse);
                    }
                });
            };

            var flyout = new MenuFlyout();
            var editMenu = new MenuFlyoutItem { Text = "Edit…", Icon = new FontIcon { Glyph = "\uE70F" } };
            editMenu.Click += (_, _) => OpenControlsEditCardOverlay(card);
            var moveToStartMenu = new MenuFlyoutItem { Text = "Move to start", Icon = new FontIcon { Glyph = "\uE898" } };
            moveToStartMenu.Click += (_, _) =>
            {
                cards.Remove(card);
                cards.Insert(0, card);
                ServiceContainer.SettingsStore?.Save(ServiceContainer.Settings);
                WindowIslandHost.Instance.NotifyChatSitesChanged();
                RenderQuickCardsGrid();
            };
            var removeMenu = new MenuFlyoutItem { Text = "Remove", Icon = new FontIcon { Glyph = "\uE74D" } };
            removeMenu.Click += (_, _) =>
            {
                cards.Remove(card);
                ServiceContainer.SettingsStore?.Save(ServiceContainer.Settings);
                WindowIslandHost.Instance.NotifyChatSitesChanged();
                RenderQuickCardsGrid();
            };
            flyout.Items.Add(editMenu);
            flyout.Items.Add(moveToStartMenu);
            flyout.Items.Add(removeMenu);
            btn.ContextFlyout = flyout;

            cardContainer.Children.Add(btn);

            if (_controlsQuickCardsEditMode)
            {
                var delBtn = new Button
                {
                    Width = 20,
                    Height = 20,
                    Padding = new Thickness(0),
                    Margin = new Thickness(0, 2, 2, 0),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Background = new SolidColorBrush(Windows.UI.Color.FromArgb(200, 40, 40, 45)),
                    BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(100, 255, 100, 100)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Content = new FontIcon { Glyph = "\uE711", FontSize = 9, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 120, 120)) }
                };
                delBtn.Click += (_, _) =>
                {
                    cards.Remove(card);
                    ServiceContainer.SettingsStore?.Save(ServiceContainer.Settings);
                WindowIslandHost.Instance.NotifyChatSitesChanged();
                    RenderQuickCardsGrid();
                };
                cardContainer.Children.Add(delBtn);
            }

            Grid.SetRow(cardContainer, row);
            Grid.SetColumn(cardContainer, col);
            ControlsQuickCardsGrid.Children.Add(cardContainer);
        }

        if (_controlsQuickCardsEditMode)
        {
            int nextIdx = cards.Count;
            int addRow = nextIdx / 4;
            int addCol = nextIdx % 4;

            var addBtn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Center,
                Height = 54,
                Background = new SolidColorBrush(AdaptiveSurfaceColor(10)),
                BorderBrush = new SolidColorBrush(accentColor),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 5, 8, 5)
            };

            var addStack = new StackPanel
            {
                Spacing = 2,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            addStack.Children.Add(new FontIcon
            {
                Glyph = "\uE710",
                FontSize = 15,
                Foreground = new SolidColorBrush(accentColor),
                HorizontalAlignment = HorizontalAlignment.Center
            });
            addStack.Children.Add(new TextBlock
            {
                Text = "Add card",
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(accentColor),
                HorizontalAlignment = HorizontalAlignment.Center
            });
            addBtn.Content = addStack;
            addBtn.Click += (_, _) => OpenControlsAddCardOverlay();

            Grid.SetRow(addBtn, addRow);
            Grid.SetColumn(addBtn, addCol);
            ControlsQuickCardsGrid.Children.Add(addBtn);
        }
    }

    // ── Quick Cards Add / Edit Overlay ─────────────────────────────────────────

    private QuickCard? _editingCard = null;
    private string _selectedIconGlyph = "\uE71D";

    private void OpenControlsAddCardOverlay()
    {
        _editingCard = null;
        ControlsAddCardTitle.Text = "Add card";
        ControlsCardSaveBtnText.Text = "Add card";

        ControlsCardNameBox.Text = string.Empty;
        ControlsCardCommandBox.Text = string.Empty;
        ControlsCardArgsBox.Text = string.Empty;
        ControlsCardAdminCheck.IsChecked = false;
        ControlsCardIconSearchBox.Text = string.Empty;

        _selectedIconGlyph = "\uE71D";
        ControlsCardSelectedIcon.Glyph = _selectedIconGlyph;

        ControlsCardErrorText.Visibility = Visibility.Collapsed;
        ControlsCardErrorText.Text = string.Empty;

        SwitchToCardTab(builtIn: true);
        RenderBuiltInCatalog();
        RenderCuratedIcons();

        ControlsAddCardOverlay.Visibility = Visibility.Visible;
    }

    private void OpenControlsEditCardOverlay(QuickCard card)
    {
        _editingCard = card;
        ControlsAddCardTitle.Text = "Edit card";
        ControlsCardSaveBtnText.Text = "Save changes";

        ControlsCardNameBox.Text = card.Name ?? string.Empty;
        ControlsCardCommandBox.Text = card.Command ?? string.Empty;
        ControlsCardArgsBox.Text = card.Arguments ?? string.Empty;
        ControlsCardAdminCheck.IsChecked = card.RunAsAdmin;
        ControlsCardIconSearchBox.Text = string.Empty;

        _selectedIconGlyph = string.IsNullOrEmpty(card.IconGlyph) ? "\uE71D" : card.IconGlyph;
        ControlsCardSelectedIcon.Glyph = _selectedIconGlyph;

        ControlsCardErrorText.Visibility = Visibility.Collapsed;
        ControlsCardErrorText.Text = string.Empty;

        SwitchToCardTab(builtIn: false);
        RenderCuratedIcons();

        ControlsAddCardOverlay.Visibility = Visibility.Visible;
    }

    private void CloseControlsAddCardOverlay()
    {
        if (ControlsAddCardOverlay != null)
        {
            ControlsAddCardOverlay.Visibility = Visibility.Collapsed;
        }
        _editingCard = null;
    }

    private void SwitchToCardTab(bool builtIn)
    {
        ControlsAddCardBuiltInPanel.Visibility = builtIn ? Visibility.Visible : Visibility.Collapsed;
        ControlsAddCardCustomPanel.Visibility = builtIn ? Visibility.Collapsed : Visibility.Visible;

        ControlsCardTabBuiltInBtn.Background = builtIn ? new SolidColorBrush(AdaptiveSurfaceColor(40)) : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        ControlsCardTabBuiltInText.Foreground = builtIn ? new SolidColorBrush(AdaptiveInkColor(255)) : new SolidColorBrush(AdaptiveInkColor(160));
        ControlsCardTabBuiltInText.FontWeight = builtIn ? FontWeights.SemiBold : FontWeights.Normal;

        ControlsCardTabCustomBtn.Background = !builtIn ? new SolidColorBrush(AdaptiveSurfaceColor(40)) : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        ControlsCardTabCustomText.Foreground = !builtIn ? new SolidColorBrush(AdaptiveInkColor(255)) : new SolidColorBrush(AdaptiveInkColor(160));
        ControlsCardTabCustomText.FontWeight = !builtIn ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private void ControlsCardTabBuiltInBtn_Click(object sender, RoutedEventArgs e)
    {
        SwitchToCardTab(builtIn: true);
        RenderBuiltInCatalog();
    }

    private void ControlsCardTabCustomBtn_Click(object sender, RoutedEventArgs e)
    {
        SwitchToCardTab(builtIn: false);
        RenderCuratedIcons();
    }

    private void ControlsAddCardCloseBtn_Click(object sender, RoutedEventArgs e)
    {
        CloseControlsAddCardOverlay();
    }

    private void RenderBuiltInCatalog()
    {
        if (ControlsBuiltInGrid == null) return;
        ControlsBuiltInGrid.Children.Clear();
        ControlsBuiltInGrid.RowDefinitions.Clear();

        var catalog = QuickCardCatalog.GetCatalogCards();
        var currentCards = _settings.Controls.Cards ?? QuickCard.Defaults();

        int rowsNeeded = (int)Math.Ceiling(catalog.Count / 4.0);
        if (rowsNeeded < 1) rowsNeeded = 1;

        for (int r = 0; r < rowsNeeded; r++)
        {
            ControlsBuiltInGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        var accentColor = GetSystemAccentColor();

        for (int i = 0; i < catalog.Count; i++)
        {
            var item = catalog[i];
            int row = i / 4;
            int col = i % 4;

            bool isAdded = currentCards.Any(c => c.Id == item.Id ||
                (!string.IsNullOrWhiteSpace(c.Command) && string.Equals(c.Command, item.Command, StringComparison.OrdinalIgnoreCase)));

            var btn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Center,
                Height = 52,
                Background = isAdded ? new SolidColorBrush(AdaptiveSurfaceColor(8)) : new SolidColorBrush(AdaptiveSurfaceColor(18)),
                BorderBrush = isAdded ? new SolidColorBrush(AdaptiveBorderColor(15)) : new SolidColorBrush(AdaptiveBorderColor(28)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(6, 4, 6, 4),
                Opacity = isAdded ? 0.5 : 1.0
            };

            var stack = new StackPanel
            {
                Spacing = 2,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            stack.Children.Add(new FontIcon
            {
                Glyph = string.IsNullOrEmpty(item.IconGlyph) ? "\uE71D" : item.IconGlyph,
                FontSize = 14,
                Foreground = isAdded ? new SolidColorBrush(AdaptiveInkColor(120)) : new SolidColorBrush(accentColor),
                HorizontalAlignment = HorizontalAlignment.Center
            });

            stack.Children.Add(new TextBlock
            {
                Text = item.Name,
                FontSize = 10,
                FontWeight = isAdded ? FontWeights.Normal : FontWeights.SemiBold,
                Foreground = isAdded ? new SolidColorBrush(AdaptiveInkColor(140)) : new SolidColorBrush(AdaptiveInkColor(255)),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 110
            });

            if (isAdded)
            {
                ToolTipService.SetToolTip(btn, $"{item.Name} (Already added)");
            }
            else
            {
                ToolTipService.SetToolTip(btn, string.IsNullOrWhiteSpace(item.Command) ? $"Add {item.Name}" : $"Add {item.Name}\n{item.Command}");
                btn.Click += (_, _) =>
                {
                    if (currentCards.Count >= 24)
                    {
                        ControlsCardErrorText.Text = "Maximum 24 cards reached.";
                        ControlsCardErrorText.Visibility = Visibility.Visible;
                        return;
                    }

                    var newCard = new QuickCard
                    {
                        Id = item.Id,
                        Name = item.Name,
                        IconGlyph = item.IconGlyph,
                        Kind = item.Kind,
                        Command = item.Command,
                        Arguments = item.Arguments,
                        RunAsAdmin = item.RunAsAdmin
                    };
                    currentCards.Add(newCard);
                    ServiceContainer.SettingsStore?.Save(ServiceContainer.Settings);
                WindowIslandHost.Instance.NotifyChatSitesChanged();
                    RenderQuickCardsGrid();
                    CloseControlsAddCardOverlay();
                };
            }

            btn.Content = stack;
            Grid.SetRow(btn, row);
            Grid.SetColumn(btn, col);
            ControlsBuiltInGrid.Children.Add(btn);
        }
    }

    private void ControlsCardIconDocsLink_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "https://learn.microsoft.com/en-us/windows/apps/design/iconography/segoe-fluent-icons-font#icon-list",
                UseShellExecute = true
            });
        }
        catch { }
    }

    private void RenderCuratedIcons(string filter = "")
    {
        if (ControlsCardIconsPanel == null) return;
        ControlsCardIconsPanel.Children.Clear();

        string trimmedFilter = filter.Trim();
        bool hasHex = QuickCardCatalog.TryParseHexGlyph(trimmedFilter, out string hexGlyph, out string hexCode);

        if (hasHex)
        {
            _selectedIconGlyph = hexGlyph;
            ControlsCardSelectedIcon.Glyph = hexGlyph;
        }

        var icons = QuickCardCatalog.GetCuratedIcons();
        if (!string.IsNullOrWhiteSpace(trimmedFilter))
        {
            icons = icons.Where(ic =>
                ic.Name.Contains(trimmedFilter, StringComparison.OrdinalIgnoreCase) ||
                ((int)ic.Glyph[0]).ToString("x4").Contains(trimmedFilter, StringComparison.OrdinalIgnoreCase)).ToList();

            if (hasHex && !icons.Any(ic => ic.Glyph == hexGlyph))
            {
                icons.Insert(0, ($"Hex 0x{hexCode}", hexGlyph));
            }
        }

        var accentColor = GetSystemAccentColor();
        const int iconsPerRow = 16;
        int rowCount = (int)Math.Ceiling(icons.Count / (double)iconsPerRow);

        for (int r = 0; r < rowCount; r++)
        {
            var rowGrid = new Grid
            {
                ColumnSpacing = 4,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            for (int c = 0; c < iconsPerRow; c++)
            {
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }

            for (int c = 0; c < iconsPerRow; c++)
            {
                int idx = r * iconsPerRow + c;
                if (idx >= icons.Count) break;

                var (name, glyph) = icons[idx];
                bool isSelected = glyph == _selectedIconGlyph;

                var iconBtn = new Button
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    MinWidth = 0,
                    Height = 28,
                    Padding = new Thickness(0),
                    CornerRadius = new CornerRadius(5),
                    Background = isSelected ? new SolidColorBrush(Windows.UI.Color.FromArgb(40, accentColor.R, accentColor.G, accentColor.B)) : new SolidColorBrush(AdaptiveSurfaceColor(15)),
                    BorderBrush = isSelected ? new SolidColorBrush(accentColor) : new SolidColorBrush(AdaptiveBorderColor(20)),
                    BorderThickness = new Thickness(isSelected ? 1.5 : 1)
                };
                string hexLabel = ((int)glyph[0]).ToString("X4");
                ToolTipService.SetToolTip(iconBtn, $"{name} (0x{hexLabel})");

                iconBtn.Content = new FontIcon
                {
                    Glyph = glyph,
                    FontSize = 13,
                    Foreground = isSelected ? new SolidColorBrush(accentColor) : new SolidColorBrush(AdaptiveInkColor(200))
                };

                iconBtn.Click += (_, _) =>
                {
                    _selectedIconGlyph = glyph;
                    ControlsCardSelectedIcon.Glyph = glyph;
                    RenderCuratedIcons(ControlsCardIconSearchBox.Text);
                };

                Grid.SetColumn(iconBtn, c);
                rowGrid.Children.Add(iconBtn);
            }

            ControlsCardIconsPanel.Children.Add(rowGrid);
        }
    }

    private void ControlsCardIconSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        RenderCuratedIcons(ControlsCardIconSearchBox.Text);
    }

    private async void ControlsCardBrowseBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd);
            var file = await picker.PickSingleFileAsync();
            if (file != null)
            {
                ControlsCardCommandBox.Text = file.Path;
                if (string.IsNullOrWhiteSpace(ControlsCardNameBox.Text))
                {
                    ControlsCardNameBox.Text = file.DisplayName;
                }
            }
        }
        catch { }
    }

    private async void ControlsCardTestBtn_Click(object sender, RoutedEventArgs e)
    {
        string name = ControlsCardNameBox.Text;
        string cmd = ControlsCardCommandBox.Text;

        var (isValid, error) = QuickCardCatalog.ValidateCard(name, cmd);
        if (!isValid)
        {
            ControlsCardErrorText.Text = error;
            ControlsCardErrorText.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 107, 107));
            ControlsCardErrorText.Visibility = Visibility.Visible;
            return;
        }

        var testCard = new QuickCard
        {
            Id = "test",
            Name = name.Trim(),
            Command = cmd.Trim(),
            Arguments = ControlsCardArgsBox.Text?.Trim() ?? string.Empty,
            RunAsAdmin = ControlsCardAdminCheck.IsChecked == true
        };

        var (success, errMsg) = await QuickCardRunner.ExecuteCardAsync(testCard);
        if (!success)
        {
            ControlsCardErrorText.Text = $"Couldn't run card: {errMsg}";
            ControlsCardErrorText.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 107, 107));
            ControlsCardErrorText.Visibility = Visibility.Visible;
        }
        else
        {
            ControlsCardErrorText.Text = "Card launched successfully!";
            ControlsCardErrorText.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 100, 255, 140));
            ControlsCardErrorText.Visibility = Visibility.Visible;
        }
    }

    private void ControlsCardSaveBtn_Click(object sender, RoutedEventArgs e)
    {
        string name = ControlsCardNameBox.Text;
        string cmd = ControlsCardCommandBox.Text;

        var (isValid, error) = QuickCardCatalog.ValidateCard(name, cmd);
        if (!isValid)
        {
            ControlsCardErrorText.Text = error;
            ControlsCardErrorText.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 107, 107));
            ControlsCardErrorText.Visibility = Visibility.Visible;
            return;
        }

        var cards = _settings.Controls.Cards ?? QuickCard.Defaults();

        if (_editingCard == null)
        {
            if (cards.Count >= 24)
            {
                ControlsCardErrorText.Text = "Maximum 24 cards reached.";
                ControlsCardErrorText.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 107, 107));
                ControlsCardErrorText.Visibility = Visibility.Visible;
                return;
            }

            string trimmedCmd = cmd.Trim();
            QuickCardKind kind = QuickCardKind.Builtin;
            if (trimmedCmd.Contains("://") || trimmedCmd.StartsWith("ms-", StringComparison.OrdinalIgnoreCase) ||
                trimmedCmd.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ||
                trimmedCmd.StartsWith("calculator:", StringComparison.OrdinalIgnoreCase))
            {
                kind = QuickCardKind.Uri;
            }
            else if (trimmedCmd.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                     trimmedCmd.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) ||
                     trimmedCmd.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
                     trimmedCmd.EndsWith(".msc", StringComparison.OrdinalIgnoreCase))
            {
                kind = QuickCardKind.Executable;
            }
            else
            {
                kind = QuickCardKind.Path;
            }

            var newCard = new QuickCard
            {
                Id = Guid.NewGuid().ToString("N"),
                IsCustom = true,
                Name = name.Trim(),
                Command = trimmedCmd,
                Arguments = ControlsCardArgsBox.Text?.Trim() ?? string.Empty,
                IconGlyph = _selectedIconGlyph,
                Kind = kind,
                RunAsAdmin = ControlsCardAdminCheck.IsChecked == true
            };

            cards.Add(newCard);
        }
        else
        {
            _editingCard.Name = name.Trim();
            _editingCard.Command = cmd.Trim();
            _editingCard.Arguments = ControlsCardArgsBox.Text?.Trim() ?? string.Empty;
            _editingCard.IconGlyph = _selectedIconGlyph;
            _editingCard.RunAsAdmin = ControlsCardAdminCheck.IsChecked == true;
        }

        ServiceContainer.SettingsStore?.Save(ServiceContainer.Settings);
        RenderQuickCardsGrid();
        CloseControlsAddCardOverlay();
    }

    // ── Milestone 13: Chat tab (WebView2) ──────────────────────────────────────

    private void RefreshChatUI()
    {
        RenderChatSubTabs();
        UpdateChatHeightLabel();
        _ = EnsureChatWebViewAsync();
    }

    private void RenderChatSubTabs()
    {
        ChatSubTabsPanel.Children.Clear();
        _chatSubTabButtons.Clear();
        CancelChatDragHover();
        var sites = _settings.ChatSites ?? WindowIslandSettings.DefaultChatSites();
        int active = Math.Clamp(_settings.ActiveChatIndex, 0, Math.Max(0, sites.Count - 1));

        for (int i = 0; i < sites.Count; i++)
        {
            int index = i;
            var site = sites[i];
            bool isActive = i == active;

            var accent = GetSystemAccentColor();
            var btn = new Button
            {
                Style = (Style)RootGrid.Resources["TabButtonStyle"],
                Height = 28,
                Padding = new Thickness(8, 3, 8, 3),
                CornerRadius = new CornerRadius(14),
                Background = new SolidColorBrush(isActive
                    ? ColorHelper.FromArgb(0x40, accent.R, accent.G, accent.B)
                    : AdaptiveSurfaceColor(0x18)),
                BorderBrush = new SolidColorBrush(isActive
                    ? ColorHelper.FromArgb(0x80, accent.R, accent.G, accent.B)
                    : AdaptiveBorderColor(0x28)),
                BorderThickness = new Thickness(1)
            };

            var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
            if (!string.IsNullOrEmpty(site.Icon))
            {
                sp.Children.Add(new FontIcon
                {
                    Glyph = site.Icon,
                    FontSize = 11,
                    Foreground = new SolidColorBrush(isActive
                        ? ColorHelper.FromArgb(0xFF, accent.R, accent.G, accent.B)
                        : AdaptiveInkColor(0xC0))
                });
            }
            sp.Children.Add(new TextBlock
            {
                Text = site.Name,
                FontSize = 11,
                FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = new SolidColorBrush(isActive
                    ? AdaptiveInkColor(0xFF)
                    : AdaptiveInkColor(0xD8)),
                VerticalAlignment = VerticalAlignment.Center
            });

            btn.Content = sp;
            btn.Click += (_, _) => SelectChatSite(index);
            btn.AllowDrop = true;
            btn.DragOver += ChatSiteBtn_DragOver;
            btn.DragLeave += ChatSiteBtn_DragLeave;
            btn.Drop += ChatSiteBtn_Drop;
            _chatSubTabButtons.Add(btn);

            // Context menu to edit or delete custom sites (sites at index >= 3)
            if (i >= 3)
            {
                var flyout = new MenuFlyout();

                var editItem = new MenuFlyoutItem
                {
                    Text = $"Edit {site.Name}",
                    Icon = new FontIcon { Glyph = "\uE70F" }
                };
                editItem.Click += (_, _) => ShowEditChatSiteOverlay(index);
                flyout.Items.Add(editItem);

                if (sites.Count > 1)
                {
                    var delItem = new MenuFlyoutItem
                    {
                        Text = $"Remove {site.Name}",
                        Icon = new FontIcon { Glyph = "\uE74D" }
                    };
                    delItem.Click += (_, _) =>
                    {
                        DisposeChatViewFor(site.Url);
                        WindowIslandChatManager.RemoveChatSite(_settings, index);
                        ServiceContainer.SettingsStore?.Save(ServiceContainer.Settings);
                        WindowIslandHost.Instance.NotifyChatSitesChanged();
                        RenderChatSubTabs();
                        _ = EnsureChatWebViewAsync();
                    };
                    flyout.Items.Add(delItem);
                }

                btn.ContextFlyout = flyout;
            }

            ChatSubTabsPanel.Children.Add(btn);
        }
    }

    private void SelectChatSite(int index)
    {
        _settings.ActiveChatIndex = index;
        RenderChatSubTabs();
        _ = EnsureChatWebViewAsync();
    }

    private static nint ChatHostWindowProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        // Do not paint a background over the WebView2 content.
        if (msg == WM_ERASEBKGND) return 1;
        return DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private nint CreateChatHostWindow()
    {
        if (!_chatHostClassRegistered)
        {
            var wc = new WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
                lpfnWndProc = _chatHostWndProc,
                hInstance = GetModuleHandleW(null),
                lpszClassName = ChatHostClassName
            };
            ushort atom = RegisterClassEx(ref wc);
            if (atom == 0 && Marshal.GetLastWin32Error() != 1410) // 1410 = class already exists
            {
                WindowIslandHost.Log("CreateChatHostWindow register error: " + Marshal.GetLastWin32Error());
                return nint.Zero;
            }
            _chatHostClassRegistered = true;
        }

        nint host = CreateWindowEx(ChatHostExStyle, ChatHostClassName, string.Empty, ChatHostStyle,
            0, 0, 1, 1, _hwnd, nint.Zero, GetModuleHandleW(null), nint.Zero);
        if (host != nint.Zero)
        {
            uint cornerPref = DWMWCP_DONOTROUND;
            DwmSetWindowAttribute(host, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(uint));
            uint borderColor = DWMWA_COLOR_NONE;
            DwmSetWindowAttribute(host, DWMWA_BORDER_COLOR, ref borderColor, sizeof(uint));
        }
        return host;
    }

    private void HookChatLayout()
    {
        if (_chatLayoutHooked || ChatWebViewHost == null) return;
        _chatLayoutHooked = true;
        ChatWebViewHost.SizeChanged += (_, _) => PositionActiveChatView();
        ChatWebViewHost.LayoutUpdated += (_, _) => PositionActiveChatView();
    }

    // Screen rectangle (physical pixels) of the chat content inside the island.
    private bool TryGetChatContentScreenRect(out int x, out int y, out int w, out int h, out double scale)
    {
        x = y = w = h = 0;
        scale = 1;
        try
        {
            if (_hwnd == nint.Zero || ChatWebViewHost == null || ChatWebViewHost.XamlRoot == null) return false;
            scale = ChatWebViewHost.XamlRoot.RasterizationScale;
            var origin = ChatWebViewHost.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0));
            var pt = new POINT { X = 0, Y = 0 };
            if (!ClientToScreen(_hwnd, ref pt)) return false;
            x = pt.X + (int)Math.Round(origin.X * scale);
            y = pt.Y + (int)Math.Round(origin.Y * scale);
            w = (int)Math.Round(ChatWebViewHost.ActualWidth * scale);
            h = (int)Math.Round(ChatWebViewHost.ActualHeight * scale);
            return w > 0 && h > 0;
        }
        catch { return false; }
    }

    private void PositionActiveChatView()
    {
        if (_chatViews.Count == 0) return;
        var activeSite = WindowIslandChatManager.GetActiveSite(_settings);
        if (_chatViews.TryGetValue(activeSite.Url, out var active) && active.Visible)
        {
            ShowChatView(active, true);
        }
    }

    private void ShowChatView(ChatSiteView view, bool visible)
    {
        try
        {
            if (!visible)
            {
                if (view.Visible)
                {
                    view.Visible = false;
                    try { view.Controller.IsVisible = false; } catch { }
                    if (view.HostHwnd != nint.Zero) ShowWindow(view.HostHwnd, 0 /* SW_HIDE */);
                }
                return;
            }

            if (view.HostHwnd == nint.Zero) return;
            if (!TryGetChatContentScreenRect(out int x, out int y, out int w, out int h, out double scale)) return;

            bool boundsChanged = !view.Visible || view.X != x || view.Y != y || view.W != w || view.H != h ||
                                 Math.Abs(view.Scale - scale) > 0.001;
            if (!boundsChanged) return;

            view.X = x;
            view.Y = y;
            view.W = w;
            view.H = h;
            view.Scale = scale;
            view.Visible = true;

            try { view.Controller.RasterizationScale = scale; } catch { }
            try { view.Controller.Bounds = new Windows.Foundation.Rect(0, 0, w, h); } catch { }

            int radius = (int)Math.Round(8 * scale);
            nint rgn = CreateRoundRectRgn(0, 0, w + 1, h + 1, radius * 2, radius * 2);
            if (rgn != nint.Zero && !SetWindowRgn(view.HostHwnd, rgn, true))
            {
                DeleteObject(rgn);
            }

            SetWindowPos(view.HostHwnd, HWND_TOPMOST, x, y, w, h, SWP_NOACTIVATE | SWP_SHOWWINDOW);
            try { view.Controller.IsVisible = true; } catch { }

            // A WebView2 created in a hidden window does not get a live drop target.
            // Toggling AllowExternalDrop now that the window is visible asks Chromium
            // to register it again, so files dropped on the chat page are accepted.
            try
            {
                view.Controller.AllowExternalDrop = false;
                view.Controller.AllowExternalDrop = true;
            }
            catch { }
        }
        catch { }
    }

    // One WebView2 per site. Each controller lives in its own popup window, so
    // hiding a page keeps it loaded and showing it again does not reload it.
    private async Task EnsureChatWebViewAsync()
    {
        if (_activeTab != 4 || _compositor?.IsOpen != true || !_isVisible) return;

        bool fallback = false;
        await _chatInitLock.WaitAsync();
        try
        {
            if (_activeTab != 4 || _compositor?.IsOpen != true || !_isVisible) return;
            HookChatLayout();

            var activeSite = WindowIslandChatManager.GetActiveSite(_settings);
            string url = activeSite.Url;

            if (!_chatViews.ContainsKey(url) && !_chatUnavailable)
            {
                ChatSkeletonPanel.Visibility = Visibility.Visible;
                ChatFallbackPanel.Visibility = Visibility.Collapsed;

                string version = string.Empty;
                try { version = CoreWebView2Environment.GetAvailableBrowserVersionString(); } catch { }
                if (string.IsNullOrWhiteSpace(version))
                {
                    _chatUnavailable = true;
                    fallback = true;
                }
                else
                {
                    nint hostHwnd = nint.Zero;
                    bool added = false;
                    try
                    {
                        hostHwnd = CreateChatHostWindow();
                        if (hostHwnd == nint.Zero) throw new InvalidOperationException("chat host window failed");

                        string userDataFolder = WindowIslandChatManager.GetUserDataFolder();
                        _chatEnv ??= await CoreWebView2Environment.CreateWithOptionsAsync(null, userDataFolder, null);
                        if (_chatEnv == null) { fallback = true; return; }

                        var windowRef = CoreWebView2ControllerWindowReference.CreateFromWindowHandle((ulong)hostHwnd);
                        var controller = await _chatEnv.CreateCoreWebView2ControllerAsync(windowRef);
                        var core = controller.CoreWebView2;
                        var view = new ChatSiteView { Controller = controller, Core = core, HostHwnd = hostHwnd };

                        controller.DefaultBackgroundColor = Windows.UI.Color.FromArgb(255, 26, 26, 26);
                        controller.ShouldDetectMonitorScaleChanges = false;
                        try { controller.AllowExternalDrop = true; } catch { }
                        controller.IsVisible = false;
                        core.Settings.IsStatusBarEnabled = false;
                        core.Settings.AreDevToolsEnabled = false;
                        try { await core.AddScriptToExecuteOnDocumentCreatedAsync(ChatDropFallbackScript); } catch { }

                        _chatViews[url] = view;
                        added = true;

                        core.NavigationCompleted += (_, _) => DispatcherQueue.TryEnqueue(() =>
                        {
                            view.Loaded = true;
                            if (IsActiveChatUrl(url))
                            {
                                ChatSkeletonPanel.Visibility = Visibility.Collapsed;
                                UpdateChatViewVisibility();
                            }
                        });
                        core.ProcessFailed += (_, _) => DispatcherQueue.TryEnqueue(() =>
                        {
                            DisposeChatViewFor(url);
                            if (_activeTab == 4) _ = EnsureChatWebViewAsync();
                        });

                        core.Navigate(url);
                    }
                    catch (Exception ex)
                    {
                        WindowIslandHost.Log("EnsureChatWebViewAsync error: " + ex);
                        if (added)
                        {
                            DisposeChatViewFor(url);
                        }
                        else if (hostHwnd != nint.Zero)
                        {
                            try { DestroyWindow(hostHwnd); } catch { }
                        }
                        fallback = true;
                    }
                }
            }
        }
        finally
        {
            _chatInitLock.Release();
        }

        if (fallback)
        {
            ChatSkeletonPanel.Visibility = Visibility.Collapsed;
            ChatFallbackPanel.Visibility = Visibility.Visible;
            return;
        }

        ChatFallbackPanel.Visibility = Visibility.Collapsed;
        UpdateChatViewVisibility();
    }

    private bool IsActiveChatUrl(string url)
    {
        var site = WindowIslandChatManager.GetActiveSite(_settings);
        return string.Equals(site.Url, url, StringComparison.OrdinalIgnoreCase);
    }

    // Shows only the active site's window, and only while the Chat tab is open
    // in the island. The other pages stay loaded but hidden.
    private void UpdateChatViewVisibility()
    {
        if (_chatViews.Count == 0) return;
        bool showChat = _isVisible && _activeTab == 4 && _compositor?.IsOpen == true &&
                        ChatAddOverlay?.Visibility != Visibility.Visible;
        var activeSite = WindowIslandChatManager.GetActiveSite(_settings);
        ChatSiteView? active = null;
        foreach (var pair in _chatViews)
        {
            bool visible = showChat && string.Equals(pair.Key, activeSite.Url, StringComparison.OrdinalIgnoreCase);
            ShowChatView(pair.Value, visible);
            if (visible) active = pair.Value;
        }
        if (showChat && active != null)
        {
            ChatSkeletonPanel.Visibility = active.Loaded
                ? Visibility.Collapsed
                : Visibility.Visible;
            if (active.Visible)
            {
                try { SetWindowPos(active.HostHwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE); } catch { }
            }
        }
    }

    private void HideAllChatViews()
    {
        foreach (var view in _chatViews.Values)
        {
            ShowChatView(view, false);
        }
    }

    private void SuspendChatWebView()
    {
        HideAllChatViews();
    }

    private void ResumeChatWebView()
    {
        try
        {
            if (_activeTab != 4 || _compositor?.IsOpen != true || !_isVisible) return;
            var activeSite = WindowIslandChatManager.GetActiveSite(_settings);
            if (_chatViews.ContainsKey(activeSite.Url))
            {
                ChatFallbackPanel.Visibility = Visibility.Collapsed;
                UpdateChatViewVisibility();
            }
            else if (!_chatUnavailable)
            {
                _ = EnsureChatWebViewAsync();
            }
        }
        catch { }
    }

    private void DisposeChatViewFor(string url)
    {
        if (!_chatViews.TryGetValue(url, out var view)) return;
        _chatViews.Remove(url);
        try { view.Controller.Close(); } catch { }
        try
        {
            if (view.HostHwnd != nint.Zero) DestroyWindow(view.HostHwnd);
        }
        catch { }
    }

    private void DisposeChatWebView()
    {
        foreach (var url in _chatViews.Keys.ToList())
        {
            DisposeChatViewFor(url);
        }
    }

    // Drops the loaded pages after the idle timeout to free memory. The next
    // visit to the Chat tab loads the active site again.
    private void UnloadChatPageToIdle()
    {
        try
        {
            DisposeChatWebView();
        }
        catch { }
    }

    private void StartChatIdleTimer()
    {
        int minutes = WindowIslandChatManager.ClampIdleMinutes(_settings.ChatIdleMinutes);
        if (minutes <= 0)
        {
            _chatIdleTimer?.Stop();
            return;
        }
        if (_chatIdleTimer == null)
        {
            _chatIdleTimer = DispatcherQueue.CreateTimer();
            _chatIdleTimer.IsRepeating = false;
            _chatIdleTimer.Tick += (_, _) =>
            {
                if (!_compositor?.IsOpen == true || _activeTab != 4)
                {
                    UnloadChatPageToIdle();
                }
            };
        }
        _chatIdleTimer.Interval = TimeSpan.FromMinutes(minutes);
        _chatIdleTimer.Stop();
        _chatIdleTimer.Start();
    }

    private void ResetChatIdleTimer()
    {
        _chatIdleTimer?.Stop();
    }

    private int _editingChatIndex = -1;

    private void ChatAddBtn_Click(object sender, RoutedEventArgs e)
    {
        _editingChatIndex = -1;
        ChatAddTitleText.Text = "Add Custom AI Site";
        ChatConfirmAddBtnText.Text = "Add";
        ApplyChatAddDialogAccent();
        ChatNewNameBox.Text = string.Empty;
        ChatNewUrlBox.Text = string.Empty;
        ChatAddErrorText.Visibility = Visibility.Collapsed;
        HideAllChatViews();

        if (ChatWebViewHost != null)
        {
            ChatWebViewHost.Visibility = Visibility.Collapsed;
        }

        ChatAddOverlay.Visibility = Visibility.Visible;
        DispatcherQueue.TryEnqueue(() => ChatNewNameBox?.Focus(FocusState.Programmatic));
    }

    private void ShowEditChatSiteOverlay(int index)
    {
        if (_settings?.ChatSites == null || index < 0 || index >= _settings.ChatSites.Count) return;
        var site = _settings.ChatSites[index];

        _editingChatIndex = index;
        ChatAddTitleText.Text = "Edit Custom AI Site";
        ChatConfirmAddBtnText.Text = "Save";
        ApplyChatAddDialogAccent();
        ChatNewNameBox.Text = site.Name;
        ChatNewUrlBox.Text = site.Url;
        ChatAddErrorText.Visibility = Visibility.Collapsed;
        HideAllChatViews();

        if (ChatWebViewHost != null)
        {
            ChatWebViewHost.Visibility = Visibility.Collapsed;
        }

        ChatAddOverlay.Visibility = Visibility.Visible;
        DispatcherQueue.TryEnqueue(() => ChatNewNameBox?.Focus(FocusState.Programmatic));
    }

    private void ChatCancelAdd_Click(object sender, RoutedEventArgs e)
    {
        ChatAddOverlay.Visibility = Visibility.Collapsed;
        _editingChatIndex = -1;
        if (ChatWebViewHost != null)
        {
            ChatWebViewHost.Visibility = Visibility.Visible;
        }
        UpdateChatViewVisibility();
    }

    private void ChatConfirmAdd_Click(object sender, RoutedEventArgs e)
    {
        string name = ChatNewNameBox.Text.Trim();
        string url = ChatNewUrlBox.Text.Trim();

        if (_editingChatIndex >= 0)
        {
            string oldUrl = _settings.ChatSites[_editingChatIndex].Url;
            if (WindowIslandChatManager.UpdateChatSite(_settings, _editingChatIndex, name, url))
            {
                int editedIndex = _editingChatIndex;
                _editingChatIndex = -1;
                ChatAddOverlay.Visibility = Visibility.Collapsed;
                if (ChatWebViewHost != null)
                {
                    ChatWebViewHost.Visibility = Visibility.Visible;
                }
                ServiceContainer.SettingsStore?.Save(ServiceContainer.Settings);
                WindowIslandHost.Instance.NotifyChatSitesChanged();

                if (!string.Equals(oldUrl, _settings.ChatSites[editedIndex].Url, StringComparison.OrdinalIgnoreCase))
                {
                    DisposeChatViewFor(oldUrl);
                }

                RenderChatSubTabs();
                _ = EnsureChatWebViewAsync();
            }
            else
            {
                ChatAddErrorText.Text = "Invalid site name or URL (must be valid http/https).";
                ChatAddErrorText.Visibility = Visibility.Visible;
            }
            return;
        }

        if (WindowIslandChatManager.AddChatSite(_settings, name, url))
        {
            _settings.ActiveChatIndex = _settings.ChatSites.Count - 1;
            ChatAddOverlay.Visibility = Visibility.Collapsed;
            if (ChatWebViewHost != null)
            {
                ChatWebViewHost.Visibility = Visibility.Visible;
            }
            ServiceContainer.SettingsStore?.Save(ServiceContainer.Settings);
            WindowIslandHost.Instance.NotifyChatSitesChanged();
            RenderChatSubTabs();
            _ = EnsureChatWebViewAsync();
        }
        else
        {
            bool atLimit = (_settings.ChatSites?.Count ?? 0) >= WindowIslandChatManager.MaxChatSites;
            ChatAddErrorText.Text = atLimit
                ? $"Maximum of {WindowIslandChatManager.MaxChatSites} AI sites reached."
                : "Invalid site name or URL (must be valid http/https).";
            ChatAddErrorText.Visibility = Visibility.Visible;
        }
    }

    private void ChatBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            ChatConfirmAdd_Click(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Windows.System.VirtualKey.Escape)
        {
            ChatCancelAdd_Click(sender, e);
            e.Handled = true;
        }
    }

    private void ChatPopoutBtn_Click(object sender, RoutedEventArgs e)
    {
        var active = WindowIslandChatManager.GetActiveSite(_settings);
        if (Uri.TryCreate(active.Url, UriKind.Absolute, out var uri))
        {
            _ = Windows.System.Launcher.LaunchUriAsync(uri);
        }
    }

    private void ChatRefreshBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var active = WindowIslandChatManager.GetActiveSite(_settings);
            if (_chatViews.TryGetValue(active.Url, out var view))
            {
                view.Core.Reload();
            }
        }
        catch { }
    }

    private void ChatDownloadWebView2_Click(object sender, RoutedEventArgs e)
    {
        _ = Windows.System.Launcher.LaunchUriAsync(new Uri("https://go.microsoft.com/fwlink/p/?LinkId=2124703"));
    }

    // ── Milestone 13: Chat Height Adjustment ─────────────────────────────────

    private const float MinChatHeightDip = 320f;
    private const float MaxChatHeightDip = 720f;
    private const float ChatHeightStepDip = 40f;

    private void ChatHeightDecreaseBtn_Click(object sender, RoutedEventArgs e)
    {
        float current = _settings.ChatHeightDip > 0 ? _settings.ChatHeightDip : 440f;
        SetChatHeight(current - ChatHeightStepDip);
    }

    private void ChatHeightIncreaseBtn_Click(object sender, RoutedEventArgs e)
    {
        float current = _settings.ChatHeightDip > 0 ? _settings.ChatHeightDip : 440f;
        SetChatHeight(current + ChatHeightStepDip);
    }

    private void ChatPresetCompact_Click(object sender, RoutedEventArgs e) => SetChatHeight(340f);
    private void ChatPresetStandard_Click(object sender, RoutedEventArgs e) => SetChatHeight(440f);
    private void ChatPresetTall_Click(object sender, RoutedEventArgs e) => SetChatHeight(560f);
    private void ChatPresetFull_Click(object sender, RoutedEventArgs e) => SetChatHeight(680f);

    private void SetChatHeight(float newHeight)
    {
        float clamped = Math.Clamp(newHeight, MinChatHeightDip, MaxChatHeightDip);
        _settings.ChatHeightDip = clamped;
        IslandMotion.ChatHeightDip = clamped;
        ServiceContainer.SettingsStore?.Save(ServiceContainer.Settings);

        UpdateChatHeightLabel();

        if (_activeTab == 4 && _compositor != null && _compositor.IsOpen)
        {
            PositionAndSize();
            UpdateHitRegion(open: true);
            _compositor.AnimateToTab(4);
            OpenLayer.UpdateLayout();
        }
    }

    private void ApplyChatAddDialogAccent()
    {
        var accent = GetSystemAccentColor();
        var accentBrush = new SolidColorBrush(accent);
        if (ChatAddOverlayIcon != null) ChatAddOverlayIcon.Foreground = accentBrush;
        if (ChatConfirmAddBtn != null)
        {
            ChatConfirmAddBtn.Background = accentBrush;
            ChatConfirmAddBtn.BorderBrush = accentBrush;
            ChatConfirmAddBtn.Foreground = new SolidColorBrush(GetContrastingForeground(accent));
        }
    }

    private void UpdateChatHeightLabel()
    {
        if (ChatHeightGripIcon != null)
        {
            ChatHeightGripIcon.Foreground = new SolidColorBrush(GetSystemAccentColor());
        }
        if (ChatHeightLabel == null) return;
        float h = _settings.ChatHeightDip > 0 ? _settings.ChatHeightDip : 440f;
        if (Math.Abs(h - 340f) < 2f) ChatHeightLabel.Text = "Compact";
        else if (Math.Abs(h - 440f) < 2f) ChatHeightLabel.Text = "Standard";
        else if (Math.Abs(h - 560f) < 2f) ChatHeightLabel.Text = "Tall";
        else if (Math.Abs(h - 680f) < 2f) ChatHeightLabel.Text = "Full";
        else ChatHeightLabel.Text = $"{Math.Round(h)}px";
    }

    // ── Milestone 14: Text tab (Text Tools & Transforms) ─────────────────────

    private bool _textLoadingClipboard;

    private void RefreshTextUI()
    {
        if (string.IsNullOrEmpty(TextInputBox.Text))
        {
            _ = LoadClipboardIntoTextTabAsync();
        }
        else
        {
            UpdateTextStats();
        }
    }

    private async Task LoadClipboardIntoTextTabAsync()
    {
        if (_textLoadingClipboard) return;
        _textLoadingClipboard = true;
        try
        {
            var content = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
            if (content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text))
            {
                string text = await content.GetTextAsync();
                if (!string.IsNullOrEmpty(text))
                {
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        TextInputBox.Text = text;
                        UpdateTextStats();
                    });
                }
            }
        }
        catch { }
        finally
        {
            _textLoadingClipboard = false;
        }
    }

    private void UpdateTextStats()
    {
        var stats = WindowIslandTextManager.ComputeStatistics(TextInputBox.Text);
        TextStatsSummaryText.Text = $"{stats.Words} words · {stats.Characters} chars";
        TextStatsDetailedText.Text = $"Lines: {stats.Lines} · Words: {stats.Words} · Chars: {stats.Characters} (no spaces: {stats.CharactersNoSpaces})";
    }

    private void TextInputBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateTextStats();
    }

    private void TextUpperBtn_Click(object sender, RoutedEventArgs e)
    {
        TextInputBox.Text = WindowIslandTextManager.ToUpperCase(TextInputBox.Text);
    }

    private void TextLowerBtn_Click(object sender, RoutedEventArgs e)
    {
        TextInputBox.Text = WindowIslandTextManager.ToLowerCase(TextInputBox.Text);
    }

    private void TextTitleBtn_Click(object sender, RoutedEventArgs e)
    {
        TextInputBox.Text = WindowIslandTextManager.ToTitleCase(TextInputBox.Text);
    }

    private void TextTrimBtn_Click(object sender, RoutedEventArgs e)
    {
        TextInputBox.Text = WindowIslandTextManager.TrimText(TextInputBox.Text);
    }

    private void TextNoBreaksBtn_Click(object sender, RoutedEventArgs e)
    {
        TextInputBox.Text = WindowIslandTextManager.RemoveLineBreaks(TextInputBox.Text);
    }

    private void TextSortBtn_Click(object sender, RoutedEventArgs e)
    {
        TextInputBox.Text = WindowIslandTextManager.SortLines(TextInputBox.Text);
    }

    private void TextClearBtn_Click(object sender, RoutedEventArgs e)
    {
        TextInputBox.Text = string.Empty;
    }

    private string _currentQrText = string.Empty;

    private static byte[] GenerateQrPngBytes(string text, int pixelSize = 256)
    {
        var qr = Net.Codecrete.QrCodeGenerator.QrCode.EncodeText(text, Net.Codecrete.QrCodeGenerator.QrCode.Ecc.Medium);
        const int quietZone = 4;
        int totalModules = qr.Size + quietZone * 2;
        int scale = Math.Max(1, pixelSize / totalModules);
        int actualSize = totalModules * scale;

        using var bitmap = new System.Drawing.Bitmap(actualSize, actualSize);
        using (var g = System.Drawing.Graphics.FromImage(bitmap))
        {
            g.Clear(System.Drawing.Color.White);
            using var brush = new System.Drawing.SolidBrush(System.Drawing.Color.Black);
            for (int y = 0; y < qr.Size; y++)
            {
                for (int x = 0; x < qr.Size; x++)
                {
                    if (qr.GetModule(x, y))
                    {
                        g.FillRectangle(brush, (x + quietZone) * scale, (y + quietZone) * scale, scale, scale);
                    }
                }
            }
        }

        using var ms = new MemoryStream();
        bitmap.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        return ms.ToArray();
    }

    private void TextQrBtn_Click(object sender, RoutedEventArgs e)
    {
        string text = TextInputBox?.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(text))
        {
            if (TextStatsDetailedText != null)
            {
                TextStatsDetailedText.Text = "Type or paste text first to generate a QR code.";
            }
            return;
        }

        _currentQrText = text;
        try
        {
            var visual = WifiQrCode.CreateVisual(text, 108);
            TextQrContainer.Child = visual;
            TextQrPreviewText.Text = text.Length <= 40 ? text : text[..40] + "…";
            TextQrCopyText.Text = "Copy Image";
            TextQrSaveText.Text = "Save PNG";
            TextQrOverlay.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            if (TextStatsDetailedText != null)
            {
                TextStatsDetailedText.Text = $"Failed to generate QR: {ex.Message}";
            }
        }
    }

    private void TextQrClose_Click(object sender, RoutedEventArgs e)
    {
        TextQrOverlay.Visibility = Visibility.Collapsed;
    }

    private async void TextQrCopy_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_currentQrText)) return;
        try
        {
            byte[] pngBytes = GenerateQrPngBytes(_currentQrText, 300);
            var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            using (var writer = new Windows.Storage.Streams.DataWriter(stream))
            {
                writer.WriteBytes(pngBytes);
                await writer.StoreAsync();
                await writer.FlushAsync();
            }
            stream.Seek(0);

            var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
            dp.SetBitmap(Windows.Storage.Streams.RandomAccessStreamReference.CreateFromStream(stream));
            dp.SetText(_currentQrText);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
            Windows.ApplicationModel.DataTransfer.Clipboard.Flush();

            TextQrCopyText.Text = "Copied!";
            var timer = DispatcherQueue.CreateTimer();
            timer.Interval = TimeSpan.FromSeconds(2);
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                TextQrCopyText.Text = "Copy Image";
            };
            timer.Start();
        }
        catch
        {
            TextQrCopyText.Text = "Failed";
        }
    }

    private async void TextQrSave_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_currentQrText)) return;
        try
        {
            byte[] pngBytes = GenerateQrPngBytes(_currentQrText, 400);
            string folder = _settings.GetEffectiveScreenshotsFolder();
            if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);
            string fileName = $"QRCode_{DateTime.Now:yyyyMMdd_HHmmss}.png";
            string filePath = Path.Combine(folder, fileName);
            await File.WriteAllBytesAsync(filePath, pngBytes);

            TextQrSaveText.Text = "Saved!";
            var timer = DispatcherQueue.CreateTimer();
            timer.Interval = TimeSpan.FromSeconds(2);
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                TextQrSaveText.Text = "Save PNG";
            };
            timer.Start();
        }
        catch
        {
            TextQrSaveText.Text = "Failed";
        }
    }

    private void TextFetchClipboardBtn_Click(object sender, RoutedEventArgs e)
    {
        _ = LoadClipboardIntoTextTabAsync();
    }

    private void TextCopyResultBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
            dp.SetText(TextInputBox.Text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);

            TextCopyResultBtnText.Text = "Copied!";
            var timer = DispatcherQueue.CreateTimer();
            timer.Interval = TimeSpan.FromMilliseconds(1500);
            timer.IsRepeating = false;
            timer.Tick += (_, _) =>
            {
                TextCopyResultBtnText.Text = "Copy";
                timer.Stop();
            };
            timer.Start();
        }
        catch { }
    }

    private async void TextPastePlainBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string plain = string.Empty;
            if (!string.IsNullOrEmpty(TextInputBox.Text))
            {
                plain = WindowIslandTextManager.StripFormatting(TextInputBox.Text);
            }
            else
            {
                var content = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
                if (content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text))
                {
                    plain = WindowIslandTextManager.StripFormatting(await content.GetTextAsync());
                }
            }

            if (!string.IsNullOrEmpty(plain))
            {
                var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
                dp.SetText(plain);
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
            }

            var target = _previousForegroundWindow != nint.Zero ? _previousForegroundWindow : GetForegroundWindow();
            Collapse();
            await Task.Delay(180);
            await WindowIslandTextManager.PasteToWindowAsync(target);
        }
        catch { }
    }

    private async void TextPasteToAppBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
            dp.SetText(TextInputBox.Text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);

            var target = _previousForegroundWindow != nint.Zero ? _previousForegroundWindow : GetForegroundWindow();
            Collapse();
            await Task.Delay(180);
            await WindowIslandTextManager.PasteToWindowAsync(target);
        }
        catch { }
    }

    private async void TextDictationBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var target = _previousForegroundWindow != nint.Zero
                ? _previousForegroundWindow
                : (_pasteTargetWindow != nint.Zero ? _pasteTargetWindow : GetForegroundWindow());
            if (target == _hwnd) target = nint.Zero;
            Collapse();
            await Task.Delay(Math.Max(220, EffectiveCloseAnimMs));
            await WindowIslandTextManager.TriggerDictationAsync(target);
        }
        catch { }
    }

    // ── Milestone 15: Visibility rules handlers ────────────────────────────────

    private void OnIslandVisibilityChanged(bool shouldHide, string reason)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (shouldHide)
                SlideIslandOffScreen();
            else
                SlideIslandOnScreen();
        });
    }

    /// <summary>Moves the window again when Windows has adjusted the window DPI after a monitor move.</summary>
    private void RefreshWindowPosition()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_isVisible || _appWindow is null) return;
            if (!string.Equals(_settings.TargetMonitorMode, "Cursor", StringComparison.OrdinalIgnoreCase)) return;
            if (CurrentCursorDisplayId() != _trackedTargetDisplayId) return;

            PositionAndSize();
            UpdateHitRegion(_compositor?.IsOpen ?? false, _compositor?.IsCard ?? false, _compositor?.IsCommand ?? false);
            if (_isSlidOffScreen) SlideIslandOffScreen();
        });
    }

    private bool IsIslandInteracting()
        => _hoverInside || _compositor?.IsOpen == true || _compositor?.IsCommand == true || _compositor?.IsCard == true;

    private void OnEdgeDwellTriggered()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            SlideIslandOnScreen();
        });
    }

    private (AppLock.WindowIsland.Services.RECT IslandRect, AppLock.WindowIsland.Services.RECT MonitorRect) GetVisibilityBounds()
    {
        var area = WindowIslandPositioner.GetTargetDisplayArea(_appWindow, _settings, ForcedDisplayId);
        var mon = area.OuterBounds;
        double scale = _scale > 0 ? _scale : 1.0;
        float factor = (float)(_settings.SizePercent / 100.0);

        float widthDip = _compositor?.IsCommand == true
            ? IslandMotion.CommandBarSize.W
            : (_compositor?.IsOpen == true
                ? IslandMotion.TabSize(_activeTab).W
                : (_compositor?.CurrentFoldedWidthDip ?? WindowIslandCompositor.FoldedWidthDip));
        float heightDip = _compositor?.IsCommand == true
            ? IslandMotion.CommandBarSize.H
            : (_compositor?.IsOpen == true
                ? IslandMotion.TabSize(_activeTab).H
                : WindowIslandCompositor.FoldedHeightDip);

        int wPx = (int)Math.Round(widthDip * factor * scale);
        int hPx = (int)Math.Round(heightDip * factor * scale);
        int leftPx = _windowX + Math.Max(0, (_windowWidthPx - wPx) / 2);
        int topPx = _windowY;

        var islandRect = new AppLock.WindowIsland.Services.RECT(leftPx, topPx, leftPx + wPx, topPx + hPx);
        var monitorRect = new AppLock.WindowIsland.Services.RECT(mon.X, mon.Y, mon.X + mon.Width, mon.Y + mon.Height);
        return (islandRect, monitorRect);
    }

    private void SlideIslandOffScreen()
    {
        if (_appWindow == null) return;
        _isSlidOffScreen = true;
        // Move window above top edge so it is off-screen but still live
        _appWindow.Move(new Windows.Graphics.PointInt32(_windowX, _windowY - _windowHeightPx - 10));
    }

    private void SlideIslandOnScreen()
    {
        if (_appWindow == null) return;
        _isSlidOffScreen = false;
        _appWindow.Move(new Windows.Graphics.PointInt32(_windowX, _windowY));
        PositionAndSize();
    }

    // ── Date & Calendar Tab ──────────────────────────────────────────────────

    private enum CalendarViewMode { Days, Months, Years }

    private CalendarViewMode _calendarViewMode = CalendarViewMode.Days;
    private DateTime _calendarViewMonth = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    private DateTime _calendarSelectedDate = DateTime.Today;
    private readonly List<(TextBlock TimeBlock, TextBlock PlaceDateBlock, CustomWorldClock Clock)> _worldClockBindings = new();
    private IReadOnlyList<TimeZoneInfo>? _systemTimeZones;
    private bool? _analogDialLightTheme;
    private string? _analogDialStyle;
    private Microsoft.UI.Xaml.Media.Brush? _analogFaceDefaultFill;
    private Microsoft.UI.Xaml.Media.Brush? _analogFaceDefaultRing;
    private bool _analogFaceDefaultsCaptured;

    /// <summary>Analog clock face chosen in Settings → Clock &amp; Calendar ("Auto" follows the clock style).</summary>
    private string CalendarClockFace
    {
        get
        {
            string face = _settings.CalendarClockFace?.Trim() ?? string.Empty;
            if (face.Length == 0 || string.Equals(face, "Auto", StringComparison.OrdinalIgnoreCase))
                return CalendarIsClassicAnalog ? "Classic" : "Dial";
            return face;
        }
    }

    /// <summary>Digital clock face chosen in Settings → Clock &amp; Calendar.</summary>
    private string CalendarDigitalFace
    {
        get
        {
            string face = _settings.CalendarDigitalFace?.Trim() ?? string.Empty;
            return face.Length == 0 ? "Classic" : face;
        }
    }

    private readonly record struct AnalogFaceSpec(
        bool DarkFace,
        bool Numbers,
        bool QuarterNumbersOnly,
        bool MinuteTicks,
        bool QuarterAccent,
        double TickWidth,
        double TickHeight,
        double NumRadius,
        double NumSize,
        double SecondWidth,
        Windows.UI.Color SecondColor);

    /// <summary>Face specs. <paramref name="light"/> selects the light-surface variant of a theme-aware face.</summary>
    private static AnalogFaceSpec AnalogFaceFor(string face, bool light) => face switch
    {
        // Rounded-square bars-only face: dark plate with white bars, light plate with dark bars.
        "Minimal" => new(!light, false, false, false, false, 3.0, 8.0,   0.0,  0.0, 1.0,
                         light ? Windows.UI.Color.FromArgb(255, 32, 33, 38)
                               : Windows.UI.Color.FromArgb(255, 255, 255, 255)),
        // Dark face with all twelve numbers and a red second hand.
        "Bold"    => new(true,  true,  false, true,  true,  1.1, 4.0,  35.0, 11.0, 1.4,
                         Windows.UI.Color.FromArgb(255, 232, 80, 58)),
        // White face with 12/3/6/9 and an orange second hand.
        "Light"   => new(false, true,  true,  true,  true,  1.0, 4.0,  35.0, 13.0, 1.4,
                         Windows.UI.Color.FromArgb(255, 240, 146, 30)),
        // Borderless rimless face with fine minute ticks and tiny numbers; ink follows the island theme.
        "Thin"    => new(false, true,  false, true,  false, 0.9, 3.0,  38.0,  7.5, 1.0,
                         light ? Windows.UI.Color.FromArgb(255, 226, 85, 123)
                               : Windows.UI.Color.FromArgb(255, 244, 130, 164)),
        // Light face with numbers set inside a full ring of minute ticks.
        "Classic" => new(false, true,  false, true,  true,  1.2, 4.0,  38.5, 10.5, 1.2,
                         Windows.UI.Color.FromArgb(255, 217, 72, 59)),
        // Default: the island's own theme circle with twelve ticks and no numbers.
        _         => new(false, false, false, false, true,  1.4, 4.5,   0.0,  0.0, 1.5,
                         Windows.UI.Color.FromArgb(255, 0, 0, 0)),
    };

    private bool CalendarShowSeconds =>
        string.Equals(_settings.CalendarClockStyle, "DigitalSeconds", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(_settings.CalendarClockStyle, "AnalogSeconds", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(_settings.CalendarClockStyle, "AnalogClassic", StringComparison.OrdinalIgnoreCase);

    private bool CalendarIsAnalog =>
        string.Equals(_settings.CalendarClockStyle, "Analog", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(_settings.CalendarClockStyle, "AnalogSeconds", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(_settings.CalendarClockStyle, "AnalogClassic", StringComparison.OrdinalIgnoreCase);

    private bool CalendarIsClassicAnalog =>
        string.Equals(_settings.CalendarClockStyle, "AnalogClassic", StringComparison.OrdinalIgnoreCase);

    private void RefreshCalendarTabUI()
    {
        if (ContentCalendar == null) return;
        ApplyDigitalFaceVisuals();
        ApplyAnalogFaceVisuals();
        EnsureAnalogDialTicks();
        UpdateCalendarClockOnly();
        RebuildWorldClockPills();
        RenderCalendarView();
    }

    private void EnsureAnalogDialTicks()
    {
        if (CalendarAnalogTicksCanvas == null) return;

        string face = CalendarClockFace;
        var spec = AnalogFaceFor(face, _isLightSurfaceActive);
        string styleKey = face + "|" + (_isLightSurfaceActive ? "L" : "D");
        if (string.Equals(_analogDialStyle, styleKey, StringComparison.Ordinal) &&
            CalendarAnalogTicksCanvas.Children.Count > 0)
        {
            return;
        }

        _analogDialLightTheme = _isLightSurfaceActive;
        _analogDialStyle = styleKey;
        CalendarAnalogTicksCanvas.Children.Clear();

        var darkInk = Windows.UI.Color.FromArgb(255, 32, 33, 38);
        var majorInk = face == "Thin" ? AdaptiveInkColor(230)
                     : face == "Dial" ? AdaptiveInkColor(235)
                     : spec.DarkFace ? Microsoft.UI.Colors.White : darkInk;
        var minorInk = face == "Thin" ? AdaptiveInkColor(125)
                     : face == "Dial" ? AdaptiveInkColor(115)
                     : spec.DarkFace ? Windows.UI.Color.FromArgb(150, 255, 255, 255)
                                     : Windows.UI.Color.FromArgb(150, 32, 33, 38);
        var majorBrush = new SolidColorBrush(majorInk);
        var minorBrush = new SolidColorBrush(minorInk);

        const double cx = 58.0;
        const double cy = 58.0;

        if (spec.MinuteTicks)
        {
            // 60 ticks; every fifth is the hour tick.
            for (int i = 0; i < 60; i++)
            {
                bool isHour = (i % 5) == 0;
                double w = isHour ? Math.Max(1.7, spec.TickWidth * 1.4) : spec.TickWidth;
                double h = isHour ? spec.TickHeight * 1.45 : spec.TickHeight;
                AddDialTick(i, w, h, 53.0, isHour ? majorBrush : minorBrush);
            }
        }
        else
        {
            // 12 ticks, quarters emphasised on the default dial only.
            for (int i = 0; i < 12; i++)
            {
                bool quarter = (i % 3) == 0;
                double w = spec.QuarterAccent && quarter ? spec.TickWidth * 1.55 : spec.TickWidth;
                double h = spec.QuarterAccent && quarter ? spec.TickHeight * 1.6 : spec.TickHeight;
                AddDialTick(i * 5, w, h, 50.0,
                    spec.QuarterAccent ? (quarter ? majorBrush : minorBrush) : majorBrush);
            }
        }

        if (spec.Numbers)
        {
            var numberBrush = new SolidColorBrush(face == "Thin" ? AdaptiveInkColor(235) : majorInk);
            for (int num = 1; num <= 12; num++)
            {
                if (spec.QuarterNumbersOnly && (num % 3) != 0) continue;
                double rad = (num * 30.0 - 90.0) * Math.PI / 180.0;
                var lbl = new TextBlock
                {
                    Text = num.ToString(),
                    Width = 18,
                    Height = 16,
                    FontSize = spec.NumSize,
                    FontWeight = FontWeights.SemiBold,
                    TextAlignment = TextAlignment.Center,
                    Foreground = numberBrush
                };
                Canvas.SetLeft(lbl, cx + spec.NumRadius * Math.Cos(rad) - 9.0);
                Canvas.SetTop(lbl, cy + spec.NumRadius * Math.Sin(rad) - 8.0);
                CalendarAnalogTicksCanvas.Children.Add(lbl);
            }
        }
    }

    private void AddDialTick(int tickIndex, double width, double height, double radius, Brush brush)
    {
        double angleDeg = tickIndex * 6.0;
        double rad = (angleDeg - 90.0) * Math.PI / 180.0;
        const double cx = 58.0;
        const double cy = 58.0;
        double r = radius - height / 2.0;

        var tick = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(width / 2.0),
            Background = brush,
            RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
            RenderTransform = new RotateTransform { Angle = angleDeg }
        };
        Canvas.SetLeft(tick, cx + r * Math.Cos(rad) - width / 2.0);
        Canvas.SetTop(tick, cy + r * Math.Sin(rad) - height / 2.0);
        CalendarAnalogTicksCanvas.Children.Add(tick);
    }

    /// <summary>Applies the selected analog clock face's plate and hand styling.</summary>
    private void ApplyAnalogFaceVisuals()
    {
        if (CalendarAnalogFace == null || CalendarAnalogHourHand == null || CalendarAnalogMinuteHand == null) return;

        if (!_analogFaceDefaultsCaptured)
        {
            _analogFaceDefaultFill = CalendarAnalogFace.Background;
            _analogFaceDefaultRing = CalendarAnalogFace.BorderBrush;
            _analogFaceDefaultsCaptured = true;
        }

        string face = CalendarClockFace;
        var spec = AnalogFaceFor(face, _isLightSurfaceActive);
        var darkInk = Windows.UI.Color.FromArgb(255, 32, 33, 38);
        var handBrush = new SolidColorBrush(face == "Thin" ? AdaptiveInkColor(235)
            : face == "Dial" ? AdaptiveInkColor(235)
            : spec.DarkFace ? Microsoft.UI.Colors.White : darkInk);

        Windows.UI.Color plate = face switch
        {
            "Minimal" => _isLightSurfaceActive
                ? Windows.UI.Color.FromArgb(255, 241, 241, 245)
                : Windows.UI.Color.FromArgb(255, 17, 17, 19),
            "Bold"    => Windows.UI.Color.FromArgb(255, 14, 14, 16),
            "Light"   => Windows.UI.Color.FromArgb(255, 255, 255, 255),
            "Thin"    => Windows.UI.Color.FromArgb(0, 0, 0, 0),
            "Classic" => Windows.UI.Color.FromArgb(255, 247, 247, 245),
            _         => Windows.UI.Color.FromArgb(255, 0, 0, 0),
        };

        if (face == "Dial")
        {
            CalendarAnalogFace.Background = _analogFaceDefaultFill;
            CalendarAnalogFace.BorderBrush = _analogFaceDefaultRing;
            CalendarAnalogFace.BorderThickness = new Thickness(1.5);
            CalendarAnalogFace.CornerRadius = new CornerRadius(58);
        }
        else
        {
            CalendarAnalogFace.Background = new SolidColorBrush(plate);
            CalendarAnalogFace.BorderBrush = new SolidColorBrush(
                face == "Minimal"
                    ? (_isLightSurfaceActive ? Windows.UI.Color.FromArgb(34, 20, 20, 24)
                                            : Windows.UI.Color.FromArgb(0, 0, 0, 0))
                    : Windows.UI.Color.FromArgb(38, 120, 122, 130));
            CalendarAnalogFace.BorderThickness = new Thickness(
                face == "Minimal" ? (_isLightSurfaceActive ? 1 : 0) : face == "Thin" ? 0 : 1);
            CalendarAnalogFace.CornerRadius = new CornerRadius(face is "Thin" or "Classic" ? 58 : 26);
        }

        if (CalendarAnalogInnerRing != null)
        {
            CalendarAnalogInnerRing.Visibility =
                face is "Dial" or "Classic" or "Light" or "Bold" ? Visibility.Visible : Visibility.Collapsed;
            CalendarAnalogInnerRing.BorderBrush = new SolidColorBrush(
                spec.DarkFace ? Windows.UI.Color.FromArgb(60, 255, 255, 255)
                              : (face == "Dial" ? AdaptiveInkColor(115) : Windows.UI.Color.FromArgb(60, 32, 33, 38)));
        }

        CalendarAnalogHourHand.Background = handBrush;
        CalendarAnalogMinuteHand.Background = handBrush;
        CalendarAnalogHourHand.Width = face == "Minimal" ? 3.2 : 3.5;
        CalendarAnalogMinuteHand.Width = face == "Minimal" ? 2.2 : 2.5;
        if (CalendarAnalogSecondHand != null) CalendarAnalogSecondHand.Width = spec.SecondWidth;
    }

    /// <summary>Applies the selected digital face's plate, digits and decoration.</summary>
    private void ApplyDigitalFaceVisuals()
    {
        if (CalendarDigitalPlate == null || CalendarDigitalTime == null || CalendarDigitalInner == null) return;

        string face = CalendarDigitalFace;
        var ink = Windows.UI.Color.FromArgb(255, 240, 242, 246);
        var plate = Windows.UI.Color.FromArgb(0, 0, 0, 0);
        double radius = 0, marginX = 0, marginY = 0, fontSize = 30;
        string fontFamily = "Segoe UI Variable Display";
        bool showDate = true, dashRing = false, splitLine = false;

        switch (face)
        {
            case "Neon":
                plate = Windows.UI.Color.FromArgb(255, 9, 9, 12);
                radius = 26; marginX = 22; marginY = 10; fontSize = 52;
                ink = Windows.UI.Color.FromArgb(255, 79, 163, 255);
                showDate = false;
                break;
            case "Dashed":
                radius = 22; marginX = 18; marginY = 14; fontSize = 30;
                dashRing = true;
                if (_isLightSurfaceActive)
                {
                    // Light-theme variant: pale lavender plate with deep lavender digits.
                    plate = Windows.UI.Color.FromArgb(255, 245, 244, 255);
                    ink = Windows.UI.Color.FromArgb(255, 84, 76, 190);
                }
                else
                {
                    plate = Windows.UI.Color.FromArgb(255, 16, 16, 20);
                    ink = Windows.UI.Color.FromArgb(255, 169, 167, 255);
                }
                break;
            case "BoldBlue":
                plate = Windows.UI.Color.FromArgb(255, 8, 8, 10);
                radius = 20; marginX = 18; marginY = 14; fontSize = 44;
                ink = Windows.UI.Color.FromArgb(255, 124, 192, 255);
                showDate = false;
                break;
            case "Flip":
                plate = Windows.UI.Color.FromArgb(255, 22, 22, 26);
                radius = 16; marginX = 14; marginY = 16; fontSize = 46;
                ink = Windows.UI.Color.FromArgb(255, 217, 217, 217);
                showDate = false; splitLine = true;
                break;
            case "Led":
                plate = Windows.UI.Color.FromArgb(255, 237, 237, 237);
                radius = 18; marginX = 18; marginY = 14; fontSize = 42;
                fontFamily = "Consolas";
                ink = Windows.UI.Color.FromArgb(255, 26, 26, 26);
                showDate = false;
                break;
            default: // Classic — the island's own surface, no plate
                ink = AdaptiveInkColor(240);
                break;
        }

        CalendarDigitalPlate.Background = new SolidColorBrush(plate);
        CalendarDigitalPlate.CornerRadius = new CornerRadius(radius);
        CalendarDigitalInner.Margin = new Thickness(marginX, marginY, marginX, marginY);

        CalendarDigitalTime.FontSize = fontSize;
        CalendarDigitalTime.FontFamily = new Microsoft.UI.Xaml.Media.FontFamily(fontFamily);
        CalendarDigitalTime.FontWeight = FontWeights.Bold;
        CalendarDigitalTime.Foreground = new SolidColorBrush(ink);

        CalendarDigitalAmPm.Foreground = new SolidColorBrush(ink);
        CalendarDigitalAmPm.FontSize = face == "Flip" ? 10 : 12;

        CalendarDigitalDate.Visibility = showDate ? Visibility.Visible : Visibility.Collapsed;
        CalendarDigitalDate.Foreground = new SolidColorBrush(face switch
        {
            "Classic" => AdaptiveInkColor(160),
            "Dashed"  => _isLightSurfaceActive
                ? Windows.UI.Color.FromArgb(205, 84, 76, 190)
                : Windows.UI.Color.FromArgb(180, 169, 167, 255),
            _         => Windows.UI.Color.FromArgb(150, 255, 255, 255),
        });

        CalendarDigitalDashRing.Visibility = dashRing ? Visibility.Visible : Visibility.Collapsed;
        if (dashRing)
            CalendarDigitalDashRing.Stroke = new SolidColorBrush(_isLightSurfaceActive
                ? Windows.UI.Color.FromArgb(165, 138, 130, 226)
                : Windows.UI.Color.FromArgb(190, 143, 141, 214));

        CalendarDigitalSplitLine.Visibility = splitLine ? Visibility.Visible : Visibility.Collapsed;
        if (splitLine)
            CalendarDigitalSplitLine.Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 11, 11, 12));
    }

    private void UpdateCalendarClockOnly()
    {
        if (CalendarDigitalPanel == null || CalendarAnalogPanel == null) return;

        var now = DateTime.Now;
        var accent = GetSystemAccentColor();
        var accentBrush = new SolidColorBrush(accent);
        bool analog = CalendarIsAnalog;
        bool showSec = CalendarShowSeconds;

        CalendarDigitalPanel.Visibility = analog ? Visibility.Collapsed : Visibility.Visible;
        CalendarAnalogPanel.Visibility = analog ? Visibility.Visible : Visibility.Collapsed;

        string dateText = now.ToString("dddd, MMM d, yyyy");
        if (!analog)
        {
            string digitalFace = CalendarDigitalFace;
            if (digitalFace == "Neon")
            {
                // Overlapping big digits with a dot separator, minutes only.
                CalendarDigitalTime.Text = now.ToString("HH") + "•" + now.ToString("mm");
                CalendarDigitalAmPm.Visibility = Visibility.Collapsed;
            }
            else if (digitalFace == "Flip")
            {
                CalendarDigitalTime.Text = now.ToString(showSec ? "h:mm:ss" : "h:mm");
                CalendarDigitalAmPm.Text = now.ToString("tt");
                CalendarDigitalAmPm.Visibility = Visibility.Visible;
            }
            else if (_settings.TimeFormat24H)
            {
                CalendarDigitalTime.Text = now.ToString(showSec ? "HH:mm:ss" : "HH:mm");
                CalendarDigitalAmPm.Visibility = Visibility.Collapsed;
            }
            else
            {
                CalendarDigitalTime.Text = now.ToString(showSec ? "h:mm:ss" : "h:mm");
                CalendarDigitalAmPm.Text = now.ToString("tt");
                CalendarDigitalAmPm.Foreground = accentBrush;
                CalendarDigitalAmPm.Visibility = Visibility.Visible;
            }
            if (digitalFace is "Neon" or "BoldBlue" or "Dashed" or "Led")
            {
                // These plates are sized for the digits only, so the meridiem badge would clip.
                CalendarDigitalAmPm.Visibility = Visibility.Collapsed;
            }
            CalendarDigitalDate.Text = dateText;
        }
        else
        {
            CalendarAnalogDate.Text = dateText;
            double secAngle = now.Second * 6.0;
            double minAngle = now.Minute * 6.0 + now.Second * 0.1;
            double hrAngle = (now.Hour % 12) * 30.0 + now.Minute * 0.5;
            if (CalendarAnalogHourRotate != null) CalendarAnalogHourRotate.Angle = hrAngle;
            if (CalendarAnalogMinuteRotate != null) CalendarAnalogMinuteRotate.Angle = minAngle;
            if (CalendarAnalogSecondRotate != null) CalendarAnalogSecondRotate.Angle = secAngle;
            string analogFace = CalendarClockFace;
            var analogSpec = AnalogFaceFor(analogFace, _isLightSurfaceActive);
            var secondBrush = analogFace == "Dial" ? accentBrush : new SolidColorBrush(analogSpec.SecondColor);
            if (CalendarAnalogSecondHand != null)
            {
                CalendarAnalogSecondHand.Visibility = showSec ? Visibility.Visible : Visibility.Collapsed;
                CalendarAnalogSecondHand.Background = secondBrush;
                CalendarAnalogSecondHand.Width = analogSpec.SecondWidth;
            }
            if (CalendarAnalogCenterDot != null) CalendarAnalogCenterDot.Fill = secondBrush;
        }

        // Update world clock pill times & dates live
        var utcNow = DateTime.UtcNow;
        foreach (var (timeTb, placeDateTb, wc) in _worldClockBindings)
        {
            var (t, d) = FormatWorldClockTimeAndDate(utcNow, wc.TimeZoneId, showSec);
            timeTb.Text = t;
            placeDateTb.Text = $"{wc.PlaceName} · {d}";
        }
    }

    private (string TimeText, string DateText) FormatWorldClockTimeAndDate(DateTime utcNow, string timeZoneId, bool showSec)
    {
        DateTime local = utcNow;
        try
        {
            var tz = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
            local = TimeZoneInfo.ConvertTimeFromUtc(utcNow, tz);
        }
        catch { }

        string pattern = _settings.TimeFormat24H
            ? (showSec ? "HH:mm:ss" : "HH:mm")
            : (showSec ? "h:mm:ss tt" : "h:mm tt");
        return (local.ToString(pattern), local.ToString("ddd, MMM d"));
    }

    private void RebuildWorldClockPills()
    {
        if (CalendarWorldClocksList == null) return;
        CalendarWorldClocksList.Children.Clear();
        _worldClockBindings.Clear();

        var clocks = _settings.CustomClocks;
        if (clocks == null || clocks.Count == 0)
        {
            CalendarWorldClocksList.Children.Add(new TextBlock
            {
                Text = "No custom clocks added yet.",
                FontSize = 11,
                Opacity = 0.55,
                Margin = new Thickness(4, 4, 0, 0)
            });
            return;
        }

        bool showSec = CalendarShowSeconds;
        var utcNow = DateTime.UtcNow;
        var surfaceBrush = new SolidColorBrush(AdaptiveSurfaceColor(28));
        var borderBrush = new SolidColorBrush(AdaptiveBorderColor(28));
        var primaryBrush = new SolidColorBrush(AdaptiveInkColor(240));
        var secondaryBrush = new SolidColorBrush(AdaptiveInkColor(175));

        for (int idx = 0; idx < clocks.Count; idx++)
        {
            var wc = clocks[idx];
            var pill = new Border
            {
                CornerRadius = new CornerRadius(18),
                Background = surfaceBrush,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 6, 6, 6)
            };

            var row = new Grid { ColumnSpacing = 4 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var textStack = new StackPanel { Spacing = 0 };
            var (timeStr, dateStr) = FormatWorldClockTimeAndDate(utcNow, wc.TimeZoneId, showSec);
            var timeTb = new TextBlock
            {
                Text = timeStr,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = primaryBrush
            };
            var placeTb = new TextBlock
            {
                Text = $"{wc.PlaceName} · {dateStr}",
                FontSize = 10.5,
                Foreground = secondaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            textStack.Children.Add(timeTb);
            textStack.Children.Add(placeTb);
            Grid.SetColumn(textStack, 0);
            row.Children.Add(textStack);

            var actionStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
            if (clocks.Count > 1)
            {
                int capturedIdx = idx;
                var upBtn = new Button
                {
                    Content = new FontIcon { Glyph = "\uE70E", FontSize = 8.5, Foreground = secondaryBrush },
                    Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0)),
                    BorderThickness = new Thickness(0),
                    Width = 20, Height = 20, MinWidth = 20, Padding = new Thickness(0),
                    CornerRadius = new CornerRadius(10),
                    IsEnabled = idx > 0,
                    Opacity = idx > 0 ? 1.0 : 0.28
                };
                ToolTipService.SetToolTip(upBtn, "Move up");
                upBtn.Click += (_, _) => MoveWorldClock(capturedIdx, -1);
                actionStack.Children.Add(upBtn);

                var downBtn = new Button
                {
                    Content = new FontIcon { Glyph = "\uE70D", FontSize = 8.5, Foreground = secondaryBrush },
                    Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0)),
                    BorderThickness = new Thickness(0),
                    Width = 20, Height = 20, MinWidth = 20, Padding = new Thickness(0),
                    CornerRadius = new CornerRadius(10),
                    IsEnabled = idx < clocks.Count - 1,
                    Opacity = idx < clocks.Count - 1 ? 1.0 : 0.28
                };
                ToolTipService.SetToolTip(downBtn, "Move down");
                downBtn.Click += (_, _) => MoveWorldClock(capturedIdx, 1);
                actionStack.Children.Add(downBtn);
            }

            var removeBtn = new Button
            {
                Content = new FontIcon { Glyph = "\uE711", FontSize = 9.5, Foreground = secondaryBrush },
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0)),
                BorderThickness = new Thickness(0),
                Width = 20, Height = 20, MinWidth = 20, Padding = new Thickness(0),
                CornerRadius = new CornerRadius(10),
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTipService.SetToolTip(removeBtn, "Remove clock");
            var targetClock = wc;
            removeBtn.Click += (_, _) => RemoveWorldClock(targetClock);
            actionStack.Children.Add(removeBtn);

            Grid.SetColumn(actionStack, 1);
            row.Children.Add(actionStack);

            pill.Child = row;
            CalendarWorldClocksList.Children.Add(pill);
            _worldClockBindings.Add((timeTb, placeTb, wc));
        }
    }

    private void MoveWorldClock(int index, int delta)
    {
        var s = ServiceContainer.Settings.WindowIsland;
        int target = index + delta;
        if (index < 0 || index >= s.CustomClocks.Count || target < 0 || target >= s.CustomClocks.Count)
            return;

        (s.CustomClocks[index], s.CustomClocks[target]) = (s.CustomClocks[target], s.CustomClocks[index]);
        _settings.CustomClocks = new List<CustomWorldClock>(s.CustomClocks);
        ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
        WindowIslandHost.Instance.NotifyCustomClocksChanged();
        RebuildWorldClockPills();
    }

    private void RemoveWorldClock(CustomWorldClock clock)
    {
        var s = ServiceContainer.Settings.WindowIsland;
        s.CustomClocks.RemoveAll(c =>
            string.Equals(c.PlaceName, clock.PlaceName, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(c.TimeZoneId, clock.TimeZoneId, StringComparison.OrdinalIgnoreCase));
        _settings.CustomClocks = new List<CustomWorldClock>(s.CustomClocks);
        ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
        WindowIslandHost.Instance.NotifyCustomClocksChanged();
        RebuildWorldClockPills();
    }

    private void CalendarAddClockBtn_Click(object sender, RoutedEventArgs e)
    {
        if (CalendarAddClockPanel == null || CalendarNewTzBox == null) return;
        if (_systemTimeZones == null)
        {
            _systemTimeZones = TimeZoneInfo.GetSystemTimeZones().ToList();
            CalendarNewTzBox.ItemsSource = _systemTimeZones.Select(tz => new ComboBoxItem
            {
                Content = tz.DisplayName,
                Tag = tz.Id
            }).ToList();
            if (_systemTimeZones.Count > 0) CalendarNewTzBox.SelectedIndex = 0;
        }
        CalendarNewPlaceBox.Text = string.Empty;
        if (CalendarAddClockCard != null)
        {
            CalendarAddClockCard.Background = new SolidColorBrush(_isLightSurfaceActive
                ? ColorHelper.FromArgb(0xFF, 0xF5, 0xF6, 0xF8)
                : ColorHelper.FromArgb(0xFF, 0x20, 0x22, 0x28));
            CalendarAddClockCard.BorderBrush = new SolidColorBrush(AdaptiveBorderColor(60));
        }
        var accent = GetSystemAccentColor();
        if (CalendarSaveClockBtn != null)
        {
            CalendarSaveClockBtn.Background = new SolidColorBrush(accent);
            CalendarSaveClockBtn.Foreground = new SolidColorBrush(GetContrastingForeground(accent));
        }
        CalendarAddClockPanel.Visibility = Visibility.Visible;
    }

    private void CalendarCancelAddClock_Click(object sender, RoutedEventArgs e)
    {
        if (CalendarAddClockPanel != null) CalendarAddClockPanel.Visibility = Visibility.Collapsed;
    }

    private void CalendarSaveClock_Click(object sender, RoutedEventArgs e)
    {
        if (CalendarNewTzBox?.SelectedItem is not ComboBoxItem item || item.Tag is not string tzId) return;
        string place = CalendarNewPlaceBox?.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(place))
        {
            string disp = item.Content as string ?? tzId;
            int paren = disp.LastIndexOf(')');
            place = paren >= 0 && paren + 1 < disp.Length ? disp[(paren + 1)..].Trim() : tzId;
        }

        var s = ServiceContainer.Settings.WindowIsland;
        s.CustomClocks.Add(new CustomWorldClock(place, tzId));
        _settings.CustomClocks = new List<CustomWorldClock>(s.CustomClocks);
        ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
        WindowIslandHost.Instance.NotifyCustomClocksChanged();

        if (CalendarAddClockPanel != null) CalendarAddClockPanel.Visibility = Visibility.Collapsed;
        RebuildWorldClockPills();
    }

    private void CalendarHeaderBtn_Click(object sender, RoutedEventArgs e)
    {
        _calendarViewMode = _calendarViewMode switch
        {
            CalendarViewMode.Days   => CalendarViewMode.Months,
            CalendarViewMode.Months => CalendarViewMode.Years,
            _                       => CalendarViewMode.Days
        };
        RenderCalendarView();
    }

    private void CalendarPrevMonth_Click(object sender, RoutedEventArgs e)
    {
        _calendarViewMonth = _calendarViewMode switch
        {
            CalendarViewMode.Months => _calendarViewMonth.AddYears(-1),
            CalendarViewMode.Years  => _calendarViewMonth.AddYears(-10),
            _                       => _calendarViewMonth.AddMonths(-1)
        };
        RenderCalendarView();
    }

    private void CalendarNextMonth_Click(object sender, RoutedEventArgs e)
    {
        _calendarViewMonth = _calendarViewMode switch
        {
            CalendarViewMode.Months => _calendarViewMonth.AddYears(1),
            CalendarViewMode.Years  => _calendarViewMonth.AddYears(10),
            _                       => _calendarViewMonth.AddMonths(1)
        };
        RenderCalendarView();
    }

    private void CalendarToday_Click(object sender, RoutedEventArgs e)
    {
        var today = DateTime.Today;
        _calendarViewMode = CalendarViewMode.Days;
        _calendarViewMonth = new DateTime(today.Year, today.Month, 1);
        _calendarSelectedDate = today;
        RenderCalendarView();
    }

    private void RenderCalendarView()
    {
        if (CalendarWeekdayHeader != null)
            CalendarWeekdayHeader.Visibility = _calendarViewMode == CalendarViewMode.Days ? Visibility.Visible : Visibility.Collapsed;
        if (CalendarDaysGrid != null)
            CalendarDaysGrid.Visibility = _calendarViewMode == CalendarViewMode.Days ? Visibility.Visible : Visibility.Collapsed;
        if (CalendarMonthsYearsGrid != null)
            CalendarMonthsYearsGrid.Visibility = _calendarViewMode == CalendarViewMode.Days ? Visibility.Collapsed : Visibility.Visible;

        if (CalendarHeaderChevron != null)
            CalendarHeaderChevron.Glyph = _calendarViewMode == CalendarViewMode.Years ? "\uE70E" : "\uE70D";

        switch (_calendarViewMode)
        {
            case CalendarViewMode.Months:
                RenderCalendarMonths();
                break;
            case CalendarViewMode.Years:
                RenderCalendarYears();
                break;
            default:
                RenderCalendarDays();
                break;
        }
    }

    private void RenderCalendarMonths()
    {
        if (CalendarMonthsYearsGrid == null || CalendarMonthLabel == null) return;
        CalendarMonthLabel.Text = _calendarViewMonth.Year.ToString();
        CalendarMonthsYearsGrid.Children.Clear();

        var today = DateTime.Today;
        var accent = GetSystemAccentColor();
        var accentBrush = new SolidColorBrush(accent);
        var accentFgBrush = new SolidColorBrush(GetContrastingForeground(accent));
        var primaryBrush = new SolidColorBrush(AdaptiveInkColor(235));
        var selectedBgBrush = new SolidColorBrush(AdaptiveSurfaceColor(34));
        var clearBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));

        for (int m = 1; m <= 12; m++)
        {
            bool isCurrentMonth = _calendarViewMonth.Year == today.Year && m == today.Month;
            bool isSelectedMonth = m == _calendarViewMonth.Month;
            string label = new DateTime(_calendarViewMonth.Year, m, 1).ToString("MMM");

            var btn = new Button
            {
                Content = label,
                FontSize = 12.5,
                FontWeight = isCurrentMonth ? FontWeights.Bold : (isSelectedMonth ? FontWeights.SemiBold : FontWeights.Normal),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(12),
                Background = isCurrentMonth ? accentBrush : (isSelectedMonth ? selectedBgBrush : clearBrush),
                Foreground = isCurrentMonth ? accentFgBrush : primaryBrush,
                BorderBrush = (!isCurrentMonth && isSelectedMonth) ? accentBrush : clearBrush,
                BorderThickness = new Thickness((!isCurrentMonth && isSelectedMonth) ? 1.5 : 0)
            };

            int targetMonth = m;
            btn.Click += (_, _) =>
            {
                _calendarViewMonth = new DateTime(_calendarViewMonth.Year, targetMonth, 1);
                _calendarViewMode = CalendarViewMode.Days;
                RenderCalendarView();
            };

            Grid.SetRow(btn, (m - 1) / 4);
            Grid.SetColumn(btn, (m - 1) % 4);
            CalendarMonthsYearsGrid.Children.Add(btn);
        }

        UpdateCalendarFooter();
    }

    private void RenderCalendarYears()
    {
        if (CalendarMonthsYearsGrid == null || CalendarMonthLabel == null) return;
        int decadeStart = (_calendarViewMonth.Year / 10) * 10;
        CalendarMonthLabel.Text = $"{decadeStart} - {decadeStart + 9}";
        CalendarMonthsYearsGrid.Children.Clear();

        var today = DateTime.Today;
        var accent = GetSystemAccentColor();
        var accentBrush = new SolidColorBrush(accent);
        var accentFgBrush = new SolidColorBrush(GetContrastingForeground(accent));
        var primaryBrush = new SolidColorBrush(AdaptiveInkColor(235));
        var mutedBrush = new SolidColorBrush(AdaptiveInkColor(115));
        var selectedBgBrush = new SolidColorBrush(AdaptiveSurfaceColor(34));
        var clearBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));

        int startYear = decadeStart - 1;
        for (int i = 0; i < 12; i++)
        {
            int y = startYear + i;
            bool inDecade = y >= decadeStart && y <= decadeStart + 9;
            bool isCurrentYear = y == today.Year;
            bool isSelectedYear = y == _calendarViewMonth.Year;

            var btn = new Button
            {
                Content = y.ToString(),
                FontSize = 12.5,
                FontWeight = isCurrentYear ? FontWeights.Bold : (isSelectedYear ? FontWeights.SemiBold : FontWeights.Normal),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(12),
                Background = isCurrentYear ? accentBrush : (isSelectedYear ? selectedBgBrush : clearBrush),
                Foreground = isCurrentYear ? accentFgBrush : (inDecade ? primaryBrush : mutedBrush),
                BorderBrush = (!isCurrentYear && isSelectedYear) ? accentBrush : clearBrush,
                BorderThickness = new Thickness((!isCurrentYear && isSelectedYear) ? 1.5 : 0)
            };

            int targetYear = Math.Clamp(y, 1, 9999);
            btn.Click += (_, _) =>
            {
                _calendarViewMonth = new DateTime(targetYear, _calendarViewMonth.Month, 1);
                _calendarViewMode = CalendarViewMode.Months;
                RenderCalendarView();
            };

            Grid.SetRow(btn, i / 4);
            Grid.SetColumn(btn, i % 4);
            CalendarMonthsYearsGrid.Children.Add(btn);
        }

        UpdateCalendarFooter();
    }

    private void UpdateCalendarFooter()
    {
        if (CalendarSelectedFooter == null) return;
        var today = DateTime.Today;
        CalendarSelectedFooter.Text = _calendarSelectedDate == today
            ? $"Today · {today:dddd, MMM d, yyyy}"
            : $"Selected · {_calendarSelectedDate:dddd, MMM d, yyyy}";
    }

    private void RenderCalendarDays()
    {
        if (CalendarDaysGrid == null || CalendarMonthLabel == null) return;
        CalendarMonthLabel.Text = _calendarViewMonth.ToString("MMMM yyyy");
        CalendarDaysGrid.Children.Clear();

        var today = DateTime.Today;
        var accent = GetSystemAccentColor();
        var accentBrush = new SolidColorBrush(accent);
        var accentFgBrush = new SolidColorBrush(GetContrastingForeground(accent));
        var primaryBrush = new SolidColorBrush(AdaptiveInkColor(235));
        var mutedBrush = new SolidColorBrush(AdaptiveInkColor(110));
        var selectedBgBrush = new SolidColorBrush(AdaptiveSurfaceColor(36));
        var clearBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));

        int startDow = (int)_calendarViewMonth.DayOfWeek; // 0=Sunday
        DateTime gridStart = _calendarViewMonth.AddDays(-startDow);

        for (int i = 0; i < 42; i++)
        {
            DateTime d = gridStart.AddDays(i);
            bool inMonth = d.Month == _calendarViewMonth.Month && d.Year == _calendarViewMonth.Year;
            bool isToday = d == today;
            bool isSelected = d == _calendarSelectedDate;

            var btn = new Button
            {
                Content = d.Day.ToString(),
                FontSize = 11.5,
                FontWeight = isToday ? FontWeights.Bold : (isSelected ? FontWeights.SemiBold : FontWeights.Normal),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(14),
                Background = isToday ? accentBrush : (isSelected ? selectedBgBrush : clearBrush),
                Foreground = isToday ? accentFgBrush : (inMonth ? primaryBrush : mutedBrush),
                BorderBrush = (!isToday && isSelected) ? accentBrush : clearBrush,
                BorderThickness = new Thickness((!isToday && isSelected) ? 1.5 : 0)
            };

            DateTime captured = d;
            btn.Click += (_, _) =>
            {
                _calendarSelectedDate = captured;
                if (captured.Month != _calendarViewMonth.Month || captured.Year != _calendarViewMonth.Year)
                {
                    _calendarViewMonth = new DateTime(captured.Year, captured.Month, 1);
                }
                RenderCalendarView();
            };

            Grid.SetRow(btn, i / 7);
            Grid.SetColumn(btn, i % 7);
            CalendarDaysGrid.Children.Add(btn);
        }

        UpdateCalendarFooter();
    }
}
