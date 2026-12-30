using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using AppLock.Services;
using AppLock.Services.FaceLock;

namespace AppLock.Views;

// Template selector to choose content based on card type
public class CardContentTemplateSelector : DataTemplateSelector
{
    public DataTemplate? BrightnessTemplate { get; set; }
    public DataTemplate? EyeCareTemplate { get; set; }
    public DataTemplate? ClipboardTemplate { get; set; }
    public DataTemplate? RingLightTemplate { get; set; }
    public DataTemplate? VolumeMixerTemplate { get; set; }
    public DataTemplate? NotificationsTemplate { get; set; }
    public DataTemplate? CustomNotificationTemplate { get; set; }
    public DataTemplate? KeyboardTemplate { get; set; }
    public DataTemplate? WifiTemplate { get; set; }
    public DataTemplate? SpeedMeterTemplate { get; set; }
    public DataTemplate? PcCheckerTemplate { get; set; }
    public DataTemplate? WindowIslandTemplate { get; set; }
    public DataTemplate? TabGroupsTemplate { get; set; }
    public DataTemplate? SyncTemplate { get; set; }
    public DataTemplate? FaceLockTemplate { get; set; }
    public DataTemplate? CameraTemplate { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item)
    {
        if (item is UtilityCard card)
        {
            return card.Id switch
            {
                "brightness" => BrightnessTemplate,
                "eyecare" => EyeCareTemplate,
                "clipboard" => ClipboardTemplate,
                "ringlight" => RingLightTemplate,
                "volumemixer" => VolumeMixerTemplate,
                "notifications" => NotificationsTemplate,
                "customnotification" => CustomNotificationTemplate,
                "keyboard" => KeyboardTemplate,
                "wifi" => WifiTemplate,
                "speedmeter" => SpeedMeterTemplate,
                "pcchecker" => PcCheckerTemplate,
                "windowisland" => WindowIslandTemplate, // Windows Native Island
                "tabgroups" => TabGroupsTemplate,
                "sync" => SyncTemplate,
                "facelock" => FaceLockTemplate,
                "camera" => CameraTemplate,
                _ => null
            };
        }
        return null;
    }

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container)
        => SelectTemplateCore(item);
}

public sealed partial class OthersPage : Page
{
    public List<UtilityCard> Cards { get; } = new();

    /// <summary>The cards currently on screen; the search box filters this collection.</summary>
    public ObservableCollection<UtilityCard> VisibleCards { get; } = new();

    private string _searchText = string.Empty;

    // Guards the programmatic IsOn revert below from re-entering the Toggled handler.
    private bool _syncingKeyboardToggle;
    private bool _syncingFaceLockToggle;
    private bool _syncingCameraToggle;

    private double _savedScrollOffset;

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        // Save scroll position so returning from a sub-page restores it
        _savedScrollOffset = CardsScrollViewer?.VerticalOffset ?? 0;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        // The switch can also be flipped on the Custom Notification page, so pick the saved value
        // back up whenever the card list is shown again.
        UpdateCustomNotificationCardState();
        // The switch also lives on the Face Lock page, so pick its real value back up.
        RefreshFaceLockCardState();
        // The switch also lives on the Camera page, so pick its real value back up.
        _ = RefreshCameraCardAsync();
        // Restore scroll position after returning from a sub-page
        if (_savedScrollOffset > 0 && CardsScrollViewer != null)
        {
            // Defer one layout pass so the ScrollViewer has its full extent before scrolling
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                CardsScrollViewer.ChangeView(null, _savedScrollOffset, null, disableAnimation: true));
        }
    }

    public OthersPage()
    {
        LoadUtilityCards();
        this.InitializeComponent();
        this.Loaded += OthersPage_Loaded;
        this.Unloaded += OthersPage_Unloaded;

        ApplyCardFilter();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _searchText = SearchBox?.Text?.Trim() ?? string.Empty;
        ApplyCardFilter();
    }

    /// <summary>
    /// Shows the cards whose title or description contains the search text. The collection is updated
    /// in place so cards that stay visible keep their expander state.
    /// </summary>
    private void ApplyCardFilter()
    {
        var matches = string.IsNullOrEmpty(_searchText)
            ? Cards
            : Cards.Where(c =>
                c.Title.Contains(_searchText, StringComparison.OrdinalIgnoreCase) ||
                c.Description.Contains(_searchText, StringComparison.OrdinalIgnoreCase)).ToList();

        for (int i = VisibleCards.Count - 1; i >= 0; i--)
        {
            if (!matches.Contains(VisibleCards[i]))
            {
                VisibleCards.RemoveAt(i);
            }
        }

        for (int i = 0; i < matches.Count; i++)
        {
            var card = matches[i];
            int existingIndex = VisibleCards.IndexOf(card);

            if (existingIndex < 0)
            {
                if (i < VisibleCards.Count)
                    VisibleCards.Insert(i, card);
                else
                    VisibleCards.Add(card);
            }
            else if (existingIndex != i)
            {
                VisibleCards.Move(existingIndex, i);
            }
        }

        NoResultsText.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OthersPage_Loaded(object sender, RoutedEventArgs e)
    {
        ServiceContainer.ClipboardEnabledChanged -= OnClipboardEnabledChanged;
        ServiceContainer.ClipboardEnabledChanged += OnClipboardEnabledChanged;
        ServiceContainer.ClipboardMonitor.PauseStateChanged -= OnClipboardPauseStateChanged;
        ServiceContainer.ClipboardMonitor.PauseStateChanged += OnClipboardPauseStateChanged;
        ServiceContainer.EyeCareEnabledChanged -= OnEyeCareEnabledChanged;
        ServiceContainer.EyeCareEnabledChanged += OnEyeCareEnabledChanged;
        ServiceContainer.RingLightEnabledChanged -= OnRingLightEnabledChanged;
        ServiceContainer.RingLightEnabledChanged += OnRingLightEnabledChanged;
        ServiceContainer.RingLightService.EnabledChanged -= OnRingLightServiceChanged;
        ServiceContainer.RingLightService.EnabledChanged += OnRingLightServiceChanged;
        ServiceContainer.VolumeMixerEnabledChanged -= OnVolumeMixerEnabledChanged;
        ServiceContainer.VolumeMixerEnabledChanged += OnVolumeMixerEnabledChanged;
        ServiceContainer.NotificationCustomizerEnabledChanged -= OnNotificationCustomizerEnabledChanged;
        ServiceContainer.NotificationCustomizerEnabledChanged += OnNotificationCustomizerEnabledChanged;
        ServiceContainer.SpeedMeterEnabledChanged -= OnSpeedMeterEnabledChanged;
        ServiceContainer.SpeedMeterEnabledChanged += OnSpeedMeterEnabledChanged;
        ServiceContainer.WindowIslandEnabledChanged -= OnWindowIslandEnabledChanged;
        ServiceContainer.WindowIslandEnabledChanged += OnWindowIslandEnabledChanged;
        ServiceContainer.KeyboardEnabledChanged -= OnKeyboardEnabledChanged;
        ServiceContainer.KeyboardEnabledChanged += OnKeyboardEnabledChanged;
        ServiceContainer.SyncAuth.StateChanged -= OnSyncStateChanged;
        ServiceContainer.SyncAuth.StateChanged += OnSyncStateChanged;
        AppLock.Services.TabGroups.TabGroupManager.Shared.GroupsChanged -= OnTabGroupsChanged;
        AppLock.Services.TabGroups.TabGroupManager.Shared.GroupsChanged += OnTabGroupsChanged;
        ServiceContainer.CameraService.AccessChanged -= OnCameraAccessChanged;
        ServiceContainer.CameraService.AccessChanged += OnCameraAccessChanged;

        // Show what the input state really is, not what was written to the settings last.
        RefreshKeyboardCardFromHardware();
        UpdateClipboardCardState();
        UpdateEyeCareCardState();
        UpdateRingLightCardState();
        UpdateVolumeMixerCardState();
        UpdateNotificationCardState();
        UpdateCustomNotificationCardState();
        UpdateSpeedMeterCardState();
        UpdateWindowIslandCardState();
        UpdateSyncCardState();
        UpdateTabGroupsCardState();
        RefreshFaceLockCardState();
        _ = RefreshCameraCardAsync();
    }

    /// <summary>Reads the camera list and permission instead of claiming "Available".</summary>
    private async System.Threading.Tasks.Task RefreshCameraCardAsync()
    {
        var card = Cards.FirstOrDefault(c => c.Id == "camera");
        if (card == null)
            return;

        try
        {
            var service = ServiceContainer.CameraService;
            var access = await service.GetAccessStateAsync();
            if (access.ManagedByPolicy && !access.Enabled)
            {
                card.Status = "Blocked by policy";
                card.StatusVisibility = Visibility.Visible;
                SetCameraCardToggle(card, isOn: false, toggleEnabled: false, statusText: "Blocked by policy");
                return;
            }

            if (!access.Enabled)
            {
                card.Status = "Blocked";
                card.StatusVisibility = Visibility.Visible;
                SetCameraCardToggle(card, isOn: false, toggleEnabled: true, statusText: "Blocked in Windows privacy settings");
                return;
            }

            var cameras = await service.GetCamerasAsync();
            if (cameras.Count == 0)
            {
                card.Status = "No camera found";
                card.StatusVisibility = Visibility.Visible;
            }
            else
            {
                card.Status = string.Empty;
                card.StatusVisibility = Visibility.Collapsed;
            }

            // The switch matches the Camera page: on only when a physical camera is enabled.
            var physical = cameras.Where(IsPhysicalCamera).ToList();
            bool deviceEnabled = true;
            if (physical.Count > 0)
            {
                deviceEnabled = false;
                foreach (var camera in physical)
                {
                    if (await service.IsDeviceEnabledAsync(camera.DeviceInstancePath))
                    {
                        deviceEnabled = true;
                        break;
                    }
                }
            }

            // The switch itself shows the state, so no status line when things are normal.
            SetCameraCardToggle(card, deviceEnabled, toggleEnabled: true, statusText: string.Empty);
        }
        catch (Exception)
        {
            card.Status = "Camera status unavailable";
        }
    }

    /// <summary>AppLock virtual cameras stay out of the enable/disable action.</summary>
    private static bool IsPhysicalCamera(AppLock.Camera.CameraInfo camera)
        => !string.IsNullOrWhiteSpace(camera.DeviceInstancePath)
           && camera.DeviceInstancePath.Contains('\\')
           && !camera.DeviceInstancePath.StartsWith("SWD\\", StringComparison.OrdinalIgnoreCase);

    private void SetCameraCardToggle(UtilityCard card, bool isOn, bool toggleEnabled, string statusText)
    {
        _syncingCameraToggle = true;
        try
        {
            card.CameraEnabled = isOn;
            card.CameraToggleEnabled = toggleEnabled;
            card.CameraStatusText = statusText;
        }
        finally
        {
            _syncingCameraToggle = false;
        }
    }

    /// <summary>The card switch and the Camera page switch share the same camera devices.</summary>
    private async void CameraToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncingCameraToggle) return;
        if (sender is not ToggleSwitch toggle || toggle.DataContext is not UtilityCard card) return;

        bool enable = toggle.IsOn;
        // A binding that sets the switch to its current value fires Toggled too. Only a real change runs.
        if (card.CameraEnabled == enable) return;

        card.CameraEnabled = enable;
        card.CameraStatusText = enable ? "Enabling..." : "Disabling...";

        bool ok = await ApplyCameraEnabledAsync(enable);
        await RefreshCameraCardAsync();

        if (!ok)
        {
            var current = Cards.FirstOrDefault(c => c.Id == "camera");
            if (current != null)
            {
                SetCameraCardToggle(current, current.CameraEnabled, current.CameraToggleEnabled,
                    "Administrator approval is required to change the camera");
            }
        }
    }

    /// <summary>
    /// Turns the camera on or off the same way as the Camera page switch: each physical camera
    /// device is enabled or disabled, and turning on also allows camera access in Windows.
    /// </summary>
    private async System.Threading.Tasks.Task<bool> ApplyCameraEnabledAsync(bool enabled)
    {
        try
        {
            var service = ServiceContainer.CameraService;
            var cameras = await service.GetCamerasAsync();
            var physical = cameras.Where(IsPhysicalCamera).ToList();

            if (physical.Count == 0)
                return await service.SetCameraAccessAsync(enabled);

            bool ok = true;
            foreach (var camera in physical)
            {
                bool currentlyEnabled = await service.IsDeviceEnabledAsync(camera.DeviceInstancePath);
                if (currentlyEnabled == enabled)
                    continue;

                if (!await service.SetDeviceEnabledAsync(camera.DeviceInstancePath, enabled))
                    ok = false;
            }

            if (ok && enabled)
                await service.SetCameraAccessAsync(true);

            return ok;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private void OpenCameraSettings_Click(object sender, RoutedEventArgs e)
    {
        Frame.Navigate(typeof(CameraPage));
    }

    private void OnCameraAccessChanged(object? sender, AppLock.Camera.CameraAccessChangedEventArgs e)
        => DispatcherQueue?.TryEnqueue(() => _ = RefreshCameraCardAsync());

    private void OthersPage_Unloaded(object sender, RoutedEventArgs e)
    {
        ServiceContainer.KeyboardEnabledChanged -= OnKeyboardEnabledChanged;
        ServiceContainer.ClipboardEnabledChanged -= OnClipboardEnabledChanged;
        ServiceContainer.ClipboardMonitor.PauseStateChanged -= OnClipboardPauseStateChanged;
        ServiceContainer.EyeCareEnabledChanged -= OnEyeCareEnabledChanged;
        ServiceContainer.RingLightEnabledChanged -= OnRingLightEnabledChanged;
        ServiceContainer.RingLightService.EnabledChanged -= OnRingLightServiceChanged;
        ServiceContainer.VolumeMixerEnabledChanged -= OnVolumeMixerEnabledChanged;
        ServiceContainer.NotificationCustomizerEnabledChanged -= OnNotificationCustomizerEnabledChanged;
        ServiceContainer.SpeedMeterEnabledChanged -= OnSpeedMeterEnabledChanged;
        ServiceContainer.WindowIslandEnabledChanged -= OnWindowIslandEnabledChanged;
        ServiceContainer.SyncAuth.StateChanged -= OnSyncStateChanged;
        AppLock.Services.TabGroups.TabGroupManager.Shared.GroupsChanged -= OnTabGroupsChanged;
        ServiceContainer.CameraService.AccessChanged -= OnCameraAccessChanged;
    }

    private void OnSyncStateChanged(object? sender, EventArgs e)
        => DispatcherQueue.TryEnqueue(UpdateSyncCardState);

    private void OnTabGroupsChanged(object? sender, EventArgs e)
        => DispatcherQueue?.TryEnqueue(UpdateTabGroupsCardState);

    private void UpdateTabGroupsCardState()
    {
        var card = Cards.FirstOrDefault(c => c.Id == "tabgroups");
        if (card is null) return;
        card.Description = AppLock.Services.TabGroups.TabGroupManager.Shared.GetOthersCardSubtitle();
    }

    /// <summary>
    /// The card only speaks up when something needs attention: not configured, signed out or an
    /// unverified address. A signed-in account needs no status line, and the account itself is on
    /// the Sync page.
    /// </summary>
    private static string DescribeSyncState()
    {
        var auth = ServiceContainer.SyncAuth;

        if (!auth.Config.IsConfigured) return "Firebase not configured";
        if (!auth.IsSignedIn) return "Not signed in";
        if (auth.NeedsEmailVerification) return "Email not verified";
        return string.Empty;
    }

    private void UpdateSyncCardState()
    {
        var card = Cards.FirstOrDefault(c => c.Id == "sync");
        if (card is null) return;

        var status = DescribeSyncState();
        card.Status = status;
        card.StatusVisibility = status.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnWindowIslandEnabledChanged(object? sender, bool enabled) => DispatcherQueue?.TryEnqueue(UpdateWindowIslandCardState);
    private void OnSpeedMeterEnabledChanged(object? sender, bool enabled) => DispatcherQueue?.TryEnqueue(UpdateSpeedMeterCardState);

    private void OnClipboardEnabledChanged(object? sender, bool enabled) => DispatcherQueue?.TryEnqueue(UpdateClipboardCardState);
    private void OnClipboardPauseStateChanged(object? sender, EventArgs e) => DispatcherQueue?.TryEnqueue(UpdateClipboardCardState);
    private void OnEyeCareEnabledChanged(object? sender, bool enabled) => DispatcherQueue?.TryEnqueue(UpdateEyeCareCardState);
    private void OnRingLightEnabledChanged(object? sender, bool enabled) => DispatcherQueue?.TryEnqueue(UpdateRingLightCardState);
    private void OnRingLightServiceChanged(object? sender, bool enabled) => DispatcherQueue?.TryEnqueue(UpdateRingLightCardState);
    private void OnVolumeMixerEnabledChanged(object? sender, bool enabled) => DispatcherQueue?.TryEnqueue(UpdateVolumeMixerCardState);
    private void OnNotificationCustomizerEnabledChanged(object? sender, bool enabled) => DispatcherQueue?.TryEnqueue(UpdateNotificationCardState);

    private void UpdateClipboardCardState()
    {
        var card = Cards.FirstOrDefault(c => c.Id == "clipboard");
        if (card != null)
        {
            card.ClipboardEnabled = ServiceContainer.Settings.Clipboard.Enabled;
        }
    }

    private void UpdateEyeCareCardState()
    {
        var card = Cards.FirstOrDefault(c => c.Id == "eyecare");
        if (card != null)
        {
            card.EyeCareEnabled = ServiceContainer.Settings.EyeCare.Enabled;
        }
    }

    private void UpdateRingLightCardState()
    {
        var card = Cards.FirstOrDefault(c => c.Id == "ringlight");
        if (card == null) return;
        card.RingLightEnabled = ServiceContainer.RingLightService.IsOn;
        // Status text is hidden for ring light card; toggle state is visible via quick settings
    }

    private void UpdateVolumeMixerCardState()
    {
        var card = Cards.FirstOrDefault(c => c.Id == "volumemixer");
        if (card != null)
        {
            card.VolumeMixerEnabled = ServiceContainer.Settings.VolumeMixer.Enabled;
        }
    }

    private void UpdateNotificationCardState()
    {
        var card = Cards.FirstOrDefault(c => c.Id == "notifications");
        if (card != null)
        {
            card.NotificationsEnabled = ServiceContainer.Settings.NotificationCustom.Enabled;
        }
    }

    private void UpdateCustomNotificationCardState()
    {
        var card = Cards.FirstOrDefault(c => c.Id == "customnotification");
        if (card != null)
        {
            card.CustomNotificationEnabled = ServiceContainer.Settings.CustomNotification.Enabled;
        }
    }

    private void LoadUtilityCards()
    {
        var allCards = new List<UtilityCard>
        {
            new UtilityCard
            {
                Id = "brightness",
                Order = 10,
                Icon = "\uE706", // Sun icon
                Title = "Brightness",
                Description = "Control screen brightness with shortcuts and a blur overlay",
                Status = "",
                StatusVisibility = Visibility.Collapsed,
                BrightnessHotkeysEnabled = ServiceContainer.Settings.Brightness.HotkeysEnabled,
                BlurHotkeyEnabled = ServiceContainer.Settings.Brightness.Blur.HotkeyEnabled,
                EyeCareEnabled = false
            },
            new UtilityCard
            {
                Id = "eyecare",
                Order = 20,
                Icon = "\uE7B3", // Eye icon
                Title = "Eye Care",
                Description = "Periodic reminders to rest your eyes with fullscreen overlays",
                Status = "",
                StatusVisibility = Visibility.Collapsed,
                BrightnessHotkeysEnabled = false,
                BlurHotkeyEnabled = false,
                EyeCareEnabled = ServiceContainer.Settings.EyeCare.Enabled
            },
            new UtilityCard
            {
                Id = "clipboard",
                Order = 40,
                Icon = "\uE8C8", // Paste / Clipboard icon
                Title = "Clipboard",
                Description = "Persistent clipboard history with custom hotkey and search",
                Status = ServiceContainer.Settings.Clipboard.Enabled ? "Capturing" : "Disabled",
                StatusVisibility = Visibility.Collapsed,
                BrightnessHotkeysEnabled = false,
                BlurHotkeyEnabled = false,
                EyeCareEnabled = false,
                ClipboardEnabled = ServiceContainer.Settings.Clipboard.Enabled
            },
            new UtilityCard
            {
                Id = "ringlight",
                Order = 50,
                Icon = "\uE781", // Light / Ring-light glyph
                Title = "Ring Light",
                Description = "Light your face during calls using your screen edges",
                Status = "",
                StatusVisibility = Visibility.Collapsed,
                BrightnessHotkeysEnabled = false,
                BlurHotkeyEnabled = false,
                EyeCareEnabled = false,
                ClipboardEnabled = false,
                RingLightEnabled = ServiceContainer.Settings.RingLight.Enabled
            },
            new UtilityCard
            {
                Id = "volumemixer",
                Order = 60,
                Icon = "\uE767", // Volume icon
                Title = "Volume Mixer",
                Description = "Floating overlay with master volume and per-app mixer",
                Status = "",
                StatusVisibility = Visibility.Collapsed,
                BrightnessHotkeysEnabled = false,
                BlurHotkeyEnabled = false,
                EyeCareEnabled = false,
                ClipboardEnabled = false,
                RingLightEnabled = false,
                VolumeMixerEnabled = ServiceContainer.Settings.VolumeMixer.Enabled
            },
            new UtilityCard
            {
                Id = "notifications",
                Order = 70,
                Icon = "\uE91C", // Notification icon
                Title = "Notifications",
                Description = "Choose where notifications appear and how they animate",
                Status = "",
                StatusVisibility = Visibility.Collapsed,
                BrightnessHotkeysEnabled = false,
                BlurHotkeyEnabled = false,
                EyeCareEnabled = false,
                ClipboardEnabled = false,
                RingLightEnabled = false,
                VolumeMixerEnabled = false,
                NotificationsEnabled = ServiceContainer.Settings.NotificationCustom.Enabled
            },
            new UtilityCard
            {
                Id = "customnotification",
                Order = 72,
                Icon = "\uE946", // Info banner
                Title = "Custom Notification",
                Description = "Your own desktop banner with position, theme, icon, action buttons and Do Not Disturb",
                Status = "",
                StatusVisibility = Visibility.Collapsed,
                CustomNotificationEnabled = ServiceContainer.Settings.CustomNotification.Enabled
            },
            new UtilityCard
            {
                Id = "keyboard",
                // PC Checker takes the order-80 slot; the keyboard keeps its place before Wi-Fi.
                Order = 84,
                Icon = "\uE92E", // Keyboard icon
                Title = "Keyboard",
                Description = "Enable or disable the integrated laptop keyboard",
                Status = "",
                StatusVisibility = Visibility.Collapsed,
                BrightnessHotkeysEnabled = false,
                BlurHotkeyEnabled = false,
                EyeCareEnabled = false,
                ClipboardEnabled = false,
                RingLightEnabled = false,
                VolumeMixerEnabled = false,
                NotificationsEnabled = false,
                KeyboardEnabled = ServiceContainer.KeyboardService.IsKeyboardEnabled()
            },
            new UtilityCard
            {
                Id = "wifi",
                Order = 85,
                Icon = "\uE701", // Wi-Fi icon
                Title = "Wi-Fi Passwords",
                Description = "View and copy the passwords of the wireless networks saved on this PC",
                Status = "",
                StatusVisibility = Visibility.Collapsed
            },
            new UtilityCard
            {
                Id = "pcchecker",
                Order = 80,
                Icon = "\uE977", // PC monitor
                Title = "PC Checker",
                Description = "Every detail about your hardware and software, with a health check",
                Status = "",
                StatusVisibility = Visibility.Collapsed
            },
            new UtilityCard
            {
                Id = "speedmeter",
                // Notifications already occupies 70, so this sits directly after Wi-Fi (85).
                Order = 86,
                Icon = "\uEC4A", // SpeedHigh (speedometer)
                Title = "Speed Meter",
                Description = "Live download and upload speed in a floating widget",
                // No status line: the live speed ticker made this card taller than its neighbours.
                Status = "",
                StatusVisibility = Visibility.Collapsed,
                SpeedMeterEnabled = ServiceContainer.Settings.SpeedMeter.Enabled
            },
            new UtilityCard
            {
                Id = "windowisland",
                Order = 90,
                Icon = "\uE7F4",
                Title = "Window Island",
                Description = "A native WinUI 3 dynamic bar at the top of your screen",
                Status = "",
                StatusVisibility = Visibility.Collapsed,
                WindowIslandEnabled = ServiceContainer.Settings.WindowIsland.Enabled
            },
            new UtilityCard
            {
                Id = "tabgroups",
                Order = 95,
                Icon = "\uE737",
                Title = "Tab Groups",
                Description = AppLock.Services.TabGroups.TabGroupManager.Shared.GetOthersCardSubtitle(),
                Status = "Beta",
                StatusVisibility = Visibility.Visible
            },
            new UtilityCard
            {
                Id = "camera",
                Order = 55,
                Icon = "\uE714", // Camera glyph
                Title = "Camera",
                Description = "Control your webcam: image, focus, zoom, flip. Add multiple Virtual Cameras",
                Status = string.Empty,
                StatusVisibility = Visibility.Collapsed
            },
            new UtilityCard
            {
                Id = "facelock",
                Order = 65,
                Icon = "\uE8D4", // Face recognition / ContactInfo glyph
                Title = "Face Unlock",
                Description = "Sign in at the Windows lock screen with your face",
                Status = string.Empty,
                StatusVisibility = Visibility.Collapsed
            },
            new UtilityCard
            {
                Id = "sync",
                Order = 100,
                Icon = "\uE753", // Cloud / sync glyph
                Title = "Sync",
                Description = "Sign in and control this PC from anywhere",
                Status = DescribeSyncState(),
                StatusVisibility = Visibility.Visible
            }
        };

        // Sort by explicit order value so order is not file-order dependent
        allCards.Sort((a, b) => a.Order.CompareTo(b.Order));
        foreach (var card in allCards)
            Cards.Add(card);
    }

    private void UtilityCard_Click(object sender, RoutedEventArgs e)
    {
        // Prevent navigation when clicking inside the expander
        if (sender is Button button && button.DataContext is UtilityCard card)
        {
            if (card.Id == "brightness")
            {
                // Navigate to BrightnessPage
                Frame.Navigate(typeof(BrightnessPage));
            }
            else if (card.Id == "eyecare")
            {
                // Navigate to EyeCarePage
                Frame.Navigate(typeof(EyeCarePage));
            }
            else if (card.Id == "windowisland")
            {
                Frame.Navigate(typeof(WindowIslandSettingsPage));
            }
            else if (card.Id == "tabgroups")
            {
                Frame.Navigate(typeof(Views.TabGroups.TabGroupsPage));
            }
            else if (card.Id == "clipboard")
            {
                // Navigate to ClipboardSettingsPage
                Frame.Navigate(typeof(ClipboardSettingsPage));
            }
            else if (card.Id == "ringlight")
            {
                Frame.Navigate(typeof(RingLightPage));
            }
            else if (card.Id == "volumemixer")
            {
                Frame.Navigate(typeof(VolumeMixerSettingsPage));
            }
            else if (card.Id == "notifications")
            {
                Frame.Navigate(typeof(NotificationsPage));
            }
            else if (card.Id == "customnotification")
            {
                Frame.Navigate(typeof(CustomNotificationPage));
            }
            else if (card.Id == "keyboard")
            {
                Frame.Navigate(typeof(KeyboardPage));
            }
            else if (card.Id == "wifi")
            {
                Frame.Navigate(typeof(WifiPasswordsPage));
            }
            else if (card.Id == "speedmeter")
            {
                Frame.Navigate(typeof(SpeedMeterPage));
            }
            else if (card.Id == "pcchecker")
            {
                Frame.Navigate(typeof(PcCheckerPage));
            }
            else if (card.Id == "sync")
            {
                Frame.Navigate(typeof(SyncSettingsPage));
            }
            else if (card.Id == "camera")
            {
                Frame.Navigate(typeof(CameraPage));
            }
            else if (card.Id == "facelock")
            {
                // If the page fails to load, say so instead of doing nothing.
                try
                {
                    Frame.Navigate(typeof(FaceLockPage));
                }
                catch (Exception ex)
                {
                    _ = ShowFaceLockErrorAsync(ex);
                }
            }
        }
    }

    // Writes the failure to a log and tells the user, so a dead click is never silent.
    private async System.Threading.Tasks.Task ShowFaceLockErrorAsync(Exception ex)
    {
        try
        {
            var dir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppLock", "Logs");
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.AppendAllText(
                System.IO.Path.Combine(dir, "facelock-nav.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\r\n\r\n");
        }
        catch { }

        var dialog = new ContentDialog
        {
            Title = "Face Unlock page did not open",
            Content = ex.Message,
            CloseButtonText = "OK",
            XamlRoot = this.XamlRoot
        };
        await dialog.ShowAsync();
    }

    private void OpenSyncSettings_Click(object sender, RoutedEventArgs e)
    {
        Frame.Navigate(typeof(SyncSettingsPage));
    }

    private void OpenWifiPasswords_Click(object sender, RoutedEventArgs e)
    {
        Frame.Navigate(typeof(WifiPasswordsPage));
    }

    private void OpenSpeedMeter_Click(object sender, RoutedEventArgs e)
    {
        Frame.Navigate(typeof(SpeedMeterPage));
    }

    private void OpenPcChecker_Click(object sender, RoutedEventArgs e)
    {
        Frame.Navigate(typeof(PcCheckerPage));
    }

    private void OpenWindowIslandSettings_Click(object sender, RoutedEventArgs e)
    {
        Frame.Navigate(typeof(WindowIslandSettingsPage));
    }

    private void OpenTabGroups_Click(object sender, RoutedEventArgs e)
    {
        Frame.Navigate(typeof(Views.TabGroups.TabGroupsPage));
    }

    private void WindowIslandToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleSwitch toggle || toggle.DataContext is not UtilityCard card) return;

        ServiceContainer.SetWindowIslandEnabled(toggle.IsOn);
        card.WindowIslandEnabled = toggle.IsOn;
        card.Status = toggle.IsOn ? "On" : "Off";
    }

    private void UpdateWindowIslandCardState()
    {
        var card = Cards.FirstOrDefault(c => c.Id == "windowisland");
        if (card == null) return;
        card.WindowIslandEnabled = ServiceContainer.Settings.WindowIsland.Enabled;
    }

    /// <summary>The card switch and the settings page share one setting, so both stay in sync.</summary>
    private void SpeedMeterToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleSwitch toggle || toggle.DataContext is not UtilityCard card) return;

        ServiceContainer.SetSpeedMeterEnabled(toggle.IsOn);
        card.SpeedMeterEnabled = toggle.IsOn;
        card.Status = toggle.IsOn ? "On" : "Off";
    }

    /// <summary>Card subtitle with the live rates; the service already ticks at most once a second.</summary>
    private void UpdateSpeedMeterCardState()
    {
        var card = Cards.FirstOrDefault(c => c.Id == "speedmeter");
        if (card == null) return;

        card.SpeedMeterEnabled = ServiceContainer.Settings.SpeedMeter.Enabled;
    }

    private void BrightnessHotkeysToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch toggle && toggle.DataContext is UtilityCard card)
        {
            ServiceContainer.Settings.Brightness.HotkeysEnabled = toggle.IsOn;
            ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
            card.BrightnessHotkeysEnabled = toggle.IsOn;
        }
    }

    private void BlurHotkeyToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch toggle && toggle.DataContext is UtilityCard card)
        {
            ServiceContainer.Settings.Brightness.Blur.HotkeyEnabled = toggle.IsOn;
            ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
            card.BlurHotkeyEnabled = toggle.IsOn;
        }
    }

    /// <summary>
    /// Shows the card's quick settings in a flyout anchored to its "Quick Settings" button. The
    /// panel floats above the grid, so neighbouring cards keep their position and size.
    /// </summary>
    private void QuickSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.DataContext is not UtilityCard card) return;

        // The quick-settings panel is built on demand, so read the live input state first; otherwise it
        // can show whatever value the card had when the page was opened.
        if (card.IsKeyboardCard) RefreshKeyboardCardFromHardware();
        // The Face Lock switch can be changed on its page, so read the installed tile before showing it.
        if (card.Id == "facelock") RefreshFaceLockCardState();
        // The camera switch can be changed on the Camera page, so read the live state before showing it.
        if (card.Id == "camera") _ = RefreshCameraCardAsync();

        var content = new ContentControl
        {
            Content = card,
            ContentTemplateSelector = (DataTemplateSelector)Resources["CardContentSelector"],
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            MinWidth = 300
        };

        var flyout = new Flyout
        {
            Content = content,
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft
        };

        flyout.ShowAt(button);
    }

    private void EyeCareToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch toggle && toggle.DataContext is UtilityCard card)
        {
            card.EyeCareEnabled = toggle.IsOn;
            ServiceContainer.SetEyeCareEnabled(toggle.IsOn);
        }
    }

    private void RingLightToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch toggle && toggle.DataContext is UtilityCard card)
        {
            card.RingLightEnabled = toggle.IsOn;
            ServiceContainer.SetRingLightEnabled(toggle.IsOn);
            UpdateRingLightCardState();
        }
    }

    private void VolumeMixerToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch toggle && toggle.DataContext is UtilityCard card)
        {
            card.VolumeMixerEnabled = toggle.IsOn;
            ServiceContainer.SetVolumeMixerEnabled(toggle.IsOn);
        }
    }

    private void CustomNotificationToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch toggle && toggle.DataContext is UtilityCard card)
        {
            card.CustomNotificationEnabled = toggle.IsOn;
            if (ServiceContainer.Settings.CustomNotification.Enabled != toggle.IsOn)
            {
                ServiceContainer.Settings.CustomNotification.Enabled = toggle.IsOn;
                ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
            }
        }
    }

    private void NotificationsToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch toggle && toggle.DataContext is UtilityCard card)
        {
            card.NotificationsEnabled = toggle.IsOn;
            if (ServiceContainer.Settings.NotificationCustom.Enabled != toggle.IsOn)
            {
                ServiceContainer.SetNotificationCustomizerEnabled(toggle.IsOn);
            }
        }
    }

    private void KeyboardToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncingKeyboardToggle) return;

        if (sender is ToggleSwitch toggle && toggle.DataContext is UtilityCard card)
        {
            bool enable = toggle.IsOn;

            // One entry point applies the input state, saves the setting and notifies the Keyboard
            // page, so the quick switch and the page toggle always show the same value.
            if (!ServiceContainer.SetKeyboardEnabled(enable))
            {
                // No admin rights / the API refused: put the switch back where it was.
                _syncingKeyboardToggle = true;
                toggle.IsOn = !enable;
                _syncingKeyboardToggle = false;
                card.KeyboardEnabled = !enable;
                return;
            }

            card.KeyboardEnabled = enable;
        }
    }

    private static string ShortFaceLockStatusText(bool on) => on
        ? "Shows on the Windows lock screen."
        : "Hidden on the Windows lock screen.";

    /// <summary>The card switch and the Face Lock page switch share one installed tile.</summary>
    private async void FaceLockScreenUnlockToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncingFaceLockToggle) return;
        if (sender is not ToggleSwitch toggle || toggle.DataContext is not UtilityCard card) return;

        var result = await FaceLockTile.SetAsync(toggle.IsOn, XamlRoot);

        card.FaceLockScreenUnlockEnabled = result.IsOn;
        card.FaceLockStatusText = result.Ok ? ShortFaceLockStatusText(result.IsOn) : result.Message;

        _syncingFaceLockToggle = true;
        try { toggle.IsOn = result.IsOn; } finally { _syncingFaceLockToggle = false; }

        UpdateFaceLockCardStatus();
    }

    /// <summary>Reads the installed tile, so the card never disagrees with the Face Lock page.</summary>
    private void RefreshFaceLockCardState()
    {
        var card = Cards.FirstOrDefault(c => c.Id == "facelock");
        if (card is null) return;

        bool on = FaceLockTile.IsTileOn();
        card.FaceLockScreenUnlockEnabled = on;
        card.FaceLockStatusText = ShortFaceLockStatusText(on);
        UpdateFaceLockCardStatus();
    }

    private void UpdateFaceLockCardStatus()
    {
        var card = Cards.FirstOrDefault(c => c.Id == "facelock");
        if (card is null) return;

        if (FaceLockTile.FaceCount() == 0)
        {
            card.Status = "Not set up";
            card.StatusVisibility = Visibility.Visible;
        }
        else
        {
            card.Status = string.Empty;
            card.StatusVisibility = Visibility.Collapsed;
        }
    }

    private void OpenFaceLockSettings_Click(object sender, RoutedEventArgs e)
    {
        Frame.Navigate(typeof(FaceLockPage));
    }

    /// <summary>Reads the actual input state so the card never disagrees with the Keyboard page.</summary>
    private void RefreshKeyboardCardFromHardware()
    {
        try
        {
            SyncKeyboardCard(ServiceContainer.KeyboardService.IsKeyboardEnabled());
        }
        catch (System.Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[OthersPage] Keyboard state read failed: {ex.Message}");
        }
    }

    /// <summary>Keeps the keyboard card's switch in step with changes made on the Keyboard page.</summary>
    private void SyncKeyboardCard(bool enabled)
    {
        var card = Cards.FirstOrDefault(c => c.Id == "keyboard");
        if (card is null || card.KeyboardEnabled == enabled) return;

        _syncingKeyboardToggle = true;
        card.KeyboardEnabled = enabled;
        _syncingKeyboardToggle = false;
    }

    private void OnKeyboardEnabledChanged(object? sender, bool enabled)
        => DispatcherQueue.TryEnqueue(RefreshKeyboardCardFromHardware);
}

public class UtilityCard : INotifyPropertyChanged
{
    private bool _brightnessHotkeysEnabled;
    private bool _blurHotkeyEnabled;
    private bool _eyeCareEnabled;
    private bool _ringLightEnabled;
    private string _status = string.Empty;

    public string Id { get; set; } = string.Empty;
    public int Order { get; set; }
    public string Icon { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    private string _description = string.Empty;
    public string Description
    {
        get => _description;
        set
        {
            if (_description != value)
            {
                _description = value;
                OnPropertyChanged();
            }
        }
    }
    
    // Visibility helpers - computed based on Id
    public bool IsBrightnessCard => Id == "brightness";
    public bool IsEyeCareCard => Id == "eyecare";
    public bool IsClipboardCard => Id == "clipboard";
    public bool IsRingLightCard => Id == "ringlight";
    public bool IsVolumeMixerCard => Id == "volumemixer";
    public bool IsNotificationsCard => Id == "notifications";
    public bool IsKeyboardCard => Id == "keyboard";
    public bool IsSyncCard => Id == "sync";
    
    public Visibility BrightnessContentVisibility => IsBrightnessCard ? Visibility.Visible : Visibility.Collapsed;
    public Visibility EyeCareContentVisibility => IsEyeCareCard ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ClipboardContentVisibility => IsClipboardCard ? Visibility.Visible : Visibility.Collapsed;
    public Visibility RingLightContentVisibility => IsRingLightCard ? Visibility.Visible : Visibility.Collapsed;
    public Visibility VolumeMixerContentVisibility => IsVolumeMixerCard ? Visibility.Visible : Visibility.Collapsed;
    public Visibility NotificationsContentVisibility => IsNotificationsCard ? Visibility.Visible : Visibility.Collapsed;
    public Visibility KeyboardContentVisibility => IsKeyboardCard ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SyncContentVisibility => IsSyncCard ? Visibility.Visible : Visibility.Collapsed;
    
    public string Status
    {
        get => _status;
        set
        {
            if (_status != value)
            {
                _status = value;
                OnPropertyChanged();
            }
        }
    }
    
    public Visibility StatusVisibility { get; set; } = Visibility.Collapsed;

    public bool BrightnessHotkeysEnabled
    {
        get => _brightnessHotkeysEnabled;
        set
        {
            if (_brightnessHotkeysEnabled != value)
            {
                _brightnessHotkeysEnabled = value;
                OnPropertyChanged();
            }
        }
    }

    public bool BlurHotkeyEnabled
    {
        get => _blurHotkeyEnabled;
        set
        {
            if (_blurHotkeyEnabled != value)
            {
                _blurHotkeyEnabled = value;
                OnPropertyChanged();
            }
        }
    }

    public bool EyeCareEnabled
    {
        get => _eyeCareEnabled;
        set
        {
            if (_eyeCareEnabled != value)
            {
                _eyeCareEnabled = value;
                OnPropertyChanged();
            }
        }
    }

    private bool _clipboardEnabled;
    public bool ClipboardEnabled
    {
        get => _clipboardEnabled;
        set
        {
            if (_clipboardEnabled != value)
            {
                _clipboardEnabled = value;
                OnPropertyChanged();
            }
        }
    }

    public bool RingLightEnabled
    {
        get => _ringLightEnabled;
        set
        {
            if (_ringLightEnabled != value)
            {
                _ringLightEnabled = value;
                OnPropertyChanged();
            }
        }
    }

    private bool _volumeMixerEnabled;
    public bool VolumeMixerEnabled
    {
        get => _volumeMixerEnabled;
        set
        {
            if (_volumeMixerEnabled != value)
            {
                _volumeMixerEnabled = value;
                OnPropertyChanged();
            }
        }
    }

    private bool _notificationsEnabled;
    public bool NotificationsEnabled
    {
        get => _notificationsEnabled;
        set
        {
            if (_notificationsEnabled != value)
            {
                _notificationsEnabled = value;
                OnPropertyChanged();
            }
        }
    }

    private bool _customNotificationEnabled;
    public bool CustomNotificationEnabled
    {
        get => _customNotificationEnabled;
        set
        {
            if (_customNotificationEnabled != value)
            {
                _customNotificationEnabled = value;
                OnPropertyChanged();
            }
        }
    }

    private bool _speedMeterEnabled;
    public bool SpeedMeterEnabled
    {
        get => _speedMeterEnabled;
        set
        {
            if (_speedMeterEnabled != value)
            {
                _speedMeterEnabled = value;
                OnPropertyChanged();
            }
        }
    }

    private bool _windowIslandEnabled;
    public bool WindowIslandEnabled
    {
        get => _windowIslandEnabled;
        set
        {
            if (_windowIslandEnabled != value)
            {
                _windowIslandEnabled = value;
                OnPropertyChanged();
            }
        }
    }

    private bool _faceLockScreenUnlockEnabled;
    public bool FaceLockScreenUnlockEnabled
    {
        get => _faceLockScreenUnlockEnabled;
        set
        {
            if (_faceLockScreenUnlockEnabled != value)
            {
                _faceLockScreenUnlockEnabled = value;
                OnPropertyChanged();
            }
        }
    }

    private string _faceLockStatusText = string.Empty;
    public string FaceLockStatusText
    {
        get => _faceLockStatusText;
        set
        {
            if (_faceLockStatusText != value)
            {
                _faceLockStatusText = value;
                OnPropertyChanged();
            }
        }
    }

    private bool _cameraEnabled = true;
    public bool CameraEnabled
    {
        get => _cameraEnabled;
        set
        {
            if (_cameraEnabled != value)
            {
                _cameraEnabled = value;
                OnPropertyChanged();
            }
        }
    }

    private bool _cameraToggleEnabled = true;
    public bool CameraToggleEnabled
    {
        get => _cameraToggleEnabled;
        set
        {
            if (_cameraToggleEnabled != value)
            {
                _cameraToggleEnabled = value;
                OnPropertyChanged();
            }
        }
    }

    private string _cameraStatusText = string.Empty;
    public string CameraStatusText
    {
        get => _cameraStatusText;
        set
        {
            if (_cameraStatusText != value)
            {
                _cameraStatusText = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CameraStatusVisibility));
            }
        }
    }

    public Visibility CameraStatusVisibility =>
        string.IsNullOrEmpty(_cameraStatusText) ? Visibility.Collapsed : Visibility.Visible;

    private bool _keyboardEnabled;
    public bool KeyboardEnabled
    {
        get => _keyboardEnabled;
        set
        {
            if (_keyboardEnabled != value)
            {
                _keyboardEnabled = value;
                OnPropertyChanged();
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

