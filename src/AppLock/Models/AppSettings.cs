using System;
using System.Collections.Generic;
using AppLock.Models.Vault;

namespace AppLock.Models;



public class AppSettings
{
    // Security
    public byte[] PasswordHash { get; set; } = Array.Empty<byte>();
    public byte[] PasswordSalt { get; set; } = Array.Empty<byte>();
    public int MaxFailedAttempts { get; set; } = 5;
    public int LockoutDurationMinutes { get; set; } = 10;
    public bool WindowsHelloEnabled { get; set; }

    /// <summary>Open the Windows Hello prompt automatically whenever AppLock asks for the password.</summary>
    public bool AutoPromptWindowsHello { get; set; } = true;
    
    // Security Questions
    public string SecurityQuestion { get; set; } = string.Empty;
    public byte[] SecurityAnswerHash { get; set; } = Array.Empty<byte>();
    public byte[] SecurityAnswerSalt { get; set; } = Array.Empty<byte>();
    
    // General
    public string Language { get; set; } = "System default";
    public string Theme { get; set; } = "System default";
    public bool StartWithWindows { get; set; }
    public bool MuteNotifications { get; set; }
    public bool IsNavPaneExpanded { get; set; } = false;
    
    // Auto & Emergency Lock
    public int AutoLockIdleMinutes { get; set; }
    public bool EmergencyHotkeyEnabled { get; set; } = true;
    public string EmergencyHotkey { get; set; } = "Ctrl+Alt+L";
    public bool KeepLockScreenOnTop { get; set; } = true;

    /// <summary>Re-lock every protected app whenever the Windows session is locked.</summary>
    public bool AutoLockOnDeviceLock { get; set; } = true;
    
    // Protection state
    public bool IsProtectionEnabled { get; set; }
    
    // Lock rules
    public List<LockRule> LockRules { get; set; } = new();

    // Network/Firewall rules
    public List<NetworkRuleEntry> NetworkRules { get; set; } = new();

    // Network Device Scanner
    public NetworkDeviceSettings NetworkDeviceScanner { get; set; } = new();
    public List<NetworkDeviceEntry> KnownNetworkDevices { get; set; } = new();
    public List<NetworkDeviceHistoryEntry> NetworkDeviceHistory { get; set; } = new();

    // Listening Ports
    public ListeningPortsSettings ListeningPorts { get; set; } = new();

    // User-configurable desktop notification (Others → Custom Notification)
    public CustomNotificationSettings CustomNotification { get; set; } = new();
    
    // Firewall settings
    public bool RequirePasswordForFirewallUnblock { get; set; } = true;
    public bool KeepRulesWhenUnblocking { get; set; } = false;
    public int ActiveConnectionsRefreshSeconds { get; set; } = 3;

    // BitLocker
    public bool BitLockerOpenDriveAfterUnlock { get; set; } = false;
    public bool BitLockerHasShownSavedPasswordNotice { get; set; } = false;
    public bool BitLockerAutoUnlockOnAppOpen { get; set; } = false;
    public List<string> BitLockerAutoUnlockVolumeGuids { get; set; } = new();
    public string BitLockerLastUnlockedSummary { get; set; } = string.Empty;
    public bool BitLockerToastNotifications { get; set; } = true;
    public int BitLockerRefreshIntervalSeconds { get; set; } = 5;
    public bool BitLockerAutoClearClipboard { get; set; } = true;
    public bool BitLockerRequireHelloOnAppStart { get; set; } = true;
    
    // Brightness
    public BrightnessSettings Brightness { get; set; } = new();
    
    // Eye Care
    public EyeCareSettings EyeCare { get; set; } = new();
    
    // Window Island (Windows Native WinUI 3 + Composition)
    public WindowIslandSettings WindowIsland { get; set; } = new();

    // Tab Groups (Beta)
    public AppLock.Models.TabGroups.TabGroupsSettings TabGroups { get; set; } = new();

    public ClipboardSettings Clipboard { get; set; } = new();

    // Ring Light
    public RingLightSettings RingLight { get; set; } = new();

    // Volume Mixer
    public VolumeMixerSettings VolumeMixer { get; set; } = new();

    // Notifications
    public NotificationCustomSettings NotificationCustom { get; set; } = new();

    // Keyboard
    public KeyboardSettings Keyboard { get; set; } = new();

    // Lock Key Indicator
    public LockKeyIndicatorSettings LockKeyIndicator { get; set; } = new();

    // Speed Meter
    public SpeedMeterSettings SpeedMeter { get; set; } = new();

    // PC Checker
    public PcChecker.PcCheckerSettings PcChecker { get; set; } = new();

    // Screen Time (usage history itself lives in screentime.db, not here)
    public ScreenTimeSettings ScreenTime { get; set; } = new();

    // Vault
    public VaultSettings Vault { get; set; } = new();

    // Web Filter (DNS filtering); see Models/WebFilterSettings.cs
    public WebFilterSettings WebFilter { get; set; } = new();

    // Sync & Remote Control add-on (secrets live in the DPAPI store, not here)
    public SyncSettings Sync { get; set; } = new();

    // Local activity log and screenshots (log.md); files stay under %LOCALAPPDATA%\AppLock\Logs
    public ActivityLogSettings ActivityLog { get; set; } = new();

    // Camera
    public CameraSettings Camera { get; set; } = new();

    // Face Lock (Windows Hello authentication for AppLock prompts)
    public FaceLockSettings FaceLock { get; set; } = new();

    // First run
    public bool IsFirstRun { get; set; } = true;
}
