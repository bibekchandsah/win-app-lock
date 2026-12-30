using System;
using System.Collections.Generic;
using System.Text;
using AppLock.Models.TabGroups;
using AppLock.Services.TabGroups;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace AppLock.Views.TabGroups;

public sealed partial class TabGroupsPage : Page
{
    private readonly WindowReparentingService _reparenting = new();
    private readonly StringBuilder _log = new();
    private List<CandidateWindowInfo> _candidates = new();
    private bool _syncingToggle;
    private bool _syncingSettings;
    private bool _isLoaded;

    public TabGroupsPage()
    {
        this.InitializeComponent();
        this.Loaded += TabGroupsPage_Loaded;
        this.Unloaded += TabGroupsPage_Unloaded;
    }

    private void TabGroupsPage_Loaded(object sender, RoutedEventArgs e)
    {
        PanicRestoreService.Shared.StateChanged -= OnStateChanged;
        PanicRestoreService.Shared.StateChanged += OnStateChanged;
        TabGroupManager.Shared.GroupsChanged -= OnStateChanged;
        TabGroupManager.Shared.GroupsChanged += OnStateChanged;
        TabGroupManager.Shared.LogMessage -= OnManagerLogMessage;
        TabGroupManager.Shared.LogMessage += OnManagerLogMessage;

        string integrity = WindowReparentingService.GetProcessIntegrityLabel(Environment.ProcessId, out _);
        ProcessIntegrityText.Text = $"Mode: Horizontal (Place tabs above) · AppLock integrity: {integrity}";
        LoadGroupingSettings();
        LoadAppearanceSettings();
        LoadVerticalSettings();
        LoadTaskbarHotkeySettings();
        LoadRulesSettings();
        RefreshWindows();
        RefreshUiState();
        _isLoaded = true;
    }

    private void TabGroupsPage_Unloaded(object sender, RoutedEventArgs e)
    {
        PanicRestoreService.Shared.StateChanged -= OnStateChanged;
        TabGroupManager.Shared.GroupsChanged -= OnStateChanged;
        TabGroupManager.Shared.LogMessage -= OnManagerLogMessage;
    }

    private void OnManagerLogMessage(object? sender, string message)
    {
        DispatcherQueue?.TryEnqueue(() => AppendLog(message));
    }

    private void LoadGroupingSettings()
    {
        _syncingSettings = true;
        try
        {
            var s = AppLock.Services.ServiceContainer.Settings.TabGroups;
            DragModeCombo.SelectedIndex = (int)s.DragGroupMode;
            DragDelayCombo.SelectedIndex = (int)s.DragDelayThreshold;
            CloseBehaviorCombo.SelectedIndex = (int)s.CloseBehavior;
            MiddleClickCombo.SelectedIndex = (int)s.MiddleClickTab;
            WholeWindowDropToggle.IsOn = s.UseWholeWindowAsDropTarget;
            SameAppOnlyToggle.IsOn = s.SameAppOnlyUnlessShift;
        }
        finally
        {
            _syncingSettings = false;
        }
    }

    private void SaveGroupingSettings()
    {
        if (!_isLoaded || _syncingSettings) return;
        if (DragModeCombo == null || DragDelayCombo == null || CloseBehaviorCombo == null ||
            MiddleClickCombo == null || WholeWindowDropToggle == null || SameAppOnlyToggle == null) return;
        var s = AppLock.Services.ServiceContainer.Settings.TabGroups;
        if (DragModeCombo.SelectedIndex >= 0) s.DragGroupMode = (DragGroupMode)DragModeCombo.SelectedIndex;
        if (DragDelayCombo.SelectedIndex >= 0) s.DragDelayThreshold = (DragDelay)DragDelayCombo.SelectedIndex;
        if (CloseBehaviorCombo.SelectedIndex >= 0) s.CloseBehavior = (CloseBehavior)CloseBehaviorCombo.SelectedIndex;
        if (MiddleClickCombo.SelectedIndex >= 0) s.MiddleClickTab = (MiddleClickTabAction)MiddleClickCombo.SelectedIndex;
        s.UseWholeWindowAsDropTarget = WholeWindowDropToggle.IsOn;
        s.SameAppOnlyUnlessShift = SameAppOnlyToggle.IsOn;
        AppLock.Services.ServiceContainer.SettingsStore.Save(AppLock.Services.ServiceContainer.Settings);
    }

    private void GroupingSetting_Changed(object sender, SelectionChangedEventArgs e) => SaveGroupingSettings();
    private void GroupingSetting_Toggled(object sender, RoutedEventArgs e) => SaveGroupingSettings();

    private void LoadAppearanceSettings()
    {
        _syncingSettings = true;
        try
        {
            var s = AppLock.Services.ServiceContainer.Settings.TabGroups;
            PlacementCombo.SelectedIndex = (int)s.DefaultPlacement;
            VisibilityCombo.SelectedIndex = (int)s.Visibility;
            BackgroundBarToggle.IsOn = s.BackgroundBar;
            TallerTabsToggle.IsOn = s.TallerTabs;
            RenderAccentColors();
        }
        finally
        {
            _syncingSettings = false;
        }
    }

    private void SaveAppearanceSettings()
    {
        if (!_isLoaded || _syncingSettings) return;
        if (PlacementCombo == null || VisibilityCombo == null ||
            BackgroundBarToggle == null || TallerTabsToggle == null) return;
        var s = AppLock.Services.ServiceContainer.Settings.TabGroups;
        if (PlacementCombo.SelectedIndex >= 0) s.DefaultPlacement = (TabPlacement)PlacementCombo.SelectedIndex;
        if (VisibilityCombo.SelectedIndex >= 0) s.Visibility = (TabVisibility)VisibilityCombo.SelectedIndex;
        s.BackgroundBar = BackgroundBarToggle.IsOn;
        s.TallerTabs = TallerTabsToggle.IsOn;
        AppLock.Services.ServiceContainer.SettingsStore.Save(AppLock.Services.ServiceContainer.Settings);
        TabGroupManager.Shared.RefreshAllAppearances();
    }

    private void AppearanceSetting_Changed(object sender, SelectionChangedEventArgs e) => SaveAppearanceSettings();
    private void AppearanceSetting_Toggled(object sender, RoutedEventArgs e) => SaveAppearanceSettings();

    private void LoadVerticalSettings()
    {
        _syncingSettings = true;
        try
        {
            var s = AppLock.Services.ServiceContainer.Settings.TabGroups;
            DefaultOrientationCombo.SelectedIndex = (int)s.DefaultOrientation;
            VerticalDockSideCombo.SelectedIndex = (int)s.VerticalDockSide;
            VerticalWidthSlider.Value = Math.Clamp(s.VerticalSidebarWidth, 160, 420);
            VerticalPinnedToggle.IsOn = s.VerticalPinned;
        }
        finally
        {
            _syncingSettings = false;
        }
    }

    private void SaveVerticalSettings()
    {
        if (!_isLoaded || _syncingSettings) return;
        if (DefaultOrientationCombo == null || VerticalDockSideCombo == null ||
            VerticalWidthSlider == null || VerticalPinnedToggle == null) return;
        var s = AppLock.Services.ServiceContainer.Settings.TabGroups;
        if (DefaultOrientationCombo.SelectedIndex >= 0) s.DefaultOrientation = (TabOrientation)DefaultOrientationCombo.SelectedIndex;
        if (VerticalDockSideCombo.SelectedIndex >= 0) s.VerticalDockSide = (DockSide)VerticalDockSideCombo.SelectedIndex;
        s.VerticalSidebarWidth = (int)Math.Clamp(VerticalWidthSlider.Value, 160, 420);
        s.VerticalPinned = VerticalPinnedToggle.IsOn;
        AppLock.Services.ServiceContainer.SettingsStore.Save(AppLock.Services.ServiceContainer.Settings);
        TabGroupManager.Shared.RefreshAllAppearances();
    }

    private void VerticalSetting_Changed(object sender, SelectionChangedEventArgs e) => SaveVerticalSettings();
    private void VerticalSetting_Toggled(object sender, RoutedEventArgs e) => SaveVerticalSettings();
    private void VerticalWidthSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e) => SaveVerticalSettings();

    private void LoadTaskbarHotkeySettings()
    {
        _syncingSettings = true;
        try
        {
            var s = AppLock.Services.ServiceContainer.Settings.TabGroups;
            TaskbarModeCombo.SelectedIndex = (int)s.TaskbarButtons;
            CycleHotkeyBox.Text = s.CycleHotkey;
            RenameHotkeyBox.Text = s.RenameTabHotkey;
            CtrlTabToggle.IsOn = s.CtrlTabSwitchesTabs;
        }
        finally
        {
            _syncingSettings = false;
        }
    }

    private void SaveTaskbarHotkeySettings()
    {
        if (!_isLoaded || _syncingSettings) return;
        if (TaskbarModeCombo == null || CycleHotkeyBox == null ||
            RenameHotkeyBox == null || CtrlTabToggle == null) return;
        var s = AppLock.Services.ServiceContainer.Settings.TabGroups;
        if (TaskbarModeCombo.SelectedIndex >= 0) s.TaskbarButtons = (TaskbarButtonMode)TaskbarModeCombo.SelectedIndex;
        s.CycleHotkey = CycleHotkeyBox.Text?.Trim() ?? "Win+`";
        s.RenameTabHotkey = RenameHotkeyBox.Text?.Trim() ?? "Ctrl+Shift+F1";
        s.CtrlTabSwitchesTabs = CtrlTabToggle.IsOn;
        AppLock.Services.ServiceContainer.SettingsStore.Save(AppLock.Services.ServiceContainer.Settings);
        TabGroupManager.Shared.RefreshAllAppearances();
    }

    private void TaskbarHotkeySetting_Changed(object sender, SelectionChangedEventArgs e) => SaveTaskbarHotkeySettings();
    private void TaskbarHotkeySetting_Toggled(object sender, RoutedEventArgs e) => SaveTaskbarHotkeySettings();

    private void CheckCycleHotkey_Click(object sender, RoutedEventArgs e)
    {
        SaveTaskbarHotkeySettings();
        var (ok, msg) = TabGroupsHotkeyService.CheckHotkeyConflict(CycleHotkeyBox.Text?.Trim());
        CycleHotkeyStatusText.Text = msg;
        AppendLog($"Cycle hotkey check ({(ok ? "OK" : "CONFLICT")}): {msg}");
    }

    private void CheckRenameHotkey_Click(object sender, RoutedEventArgs e)
    {
        SaveTaskbarHotkeySettings();
        var (ok, msg) = TabGroupsHotkeyService.CheckHotkeyConflict(RenameHotkeyBox.Text?.Trim());
        RenameHotkeyStatusText.Text = msg;
        AppendLog($"Rename hotkey check ({(ok ? "OK" : "CONFLICT")}): {msg}");
    }

    private void LoadRulesSettings()
    {
        _syncingSettings = true;
        try
        {
            var s = AppLock.Services.ServiceContainer.Settings.TabGroups;
            TabGroupRulesEngine.EnsureDefaultBlockList(s);
            AutoGroupIdenticalToggle.IsOn = s.AutoGroupIdenticalWindows;
            GroupOnModifierToggle.IsOn = s.GroupNewWindowsOnModifierKey;
            AllowListModeToggle.IsOn = s.AllowListModeEnabled;
            AllowBlankRulesToggle.IsOn = s.AllowBlankCatchAllRules;
            BlockedAppsBox.Text = string.Join(", ", s.BlockedAppIds);
            AllowedAppsBox.Text = string.Join(", ", s.AllowedAppIdsOnly);
            RenderSavedGroups();
        }
        finally
        {
            _syncingSettings = false;
        }
    }

    private void RulesSetting_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_isLoaded || _syncingSettings) return;
        if (AutoGroupIdenticalToggle == null || GroupOnModifierToggle == null ||
            AllowListModeToggle == null || AllowBlankRulesToggle == null) return;
        var s = AppLock.Services.ServiceContainer.Settings.TabGroups;
        s.AutoGroupIdenticalWindows = AutoGroupIdenticalToggle.IsOn;
        s.GroupNewWindowsOnModifierKey = GroupOnModifierToggle.IsOn;
        s.AllowListModeEnabled = AllowListModeToggle.IsOn;
        s.AllowBlankCatchAllRules = AllowBlankRulesToggle.IsOn;
        AppLock.Services.ServiceContainer.SettingsStore.Save(AppLock.Services.ServiceContainer.Settings);
    }

    private void SaveListsButton_Click(object sender, RoutedEventArgs e)
    {
        var s = AppLock.Services.ServiceContainer.Settings.TabGroups;
        s.BlockedAppIds = ParseCsv(BlockedAppsBox.Text);
        s.AllowedAppIdsOnly = ParseCsv(AllowedAppsBox.Text);
        AppLock.Services.ServiceContainer.SettingsStore.Save(AppLock.Services.ServiceContainer.Settings);
        AppendLog($"Saved lists: {s.BlockedAppIds.Count} blocked, {s.AllowedAppIdsOnly.Count} allowed.");
    }

    private void SaveActiveGroup_Click(object sender, RoutedEventArgs e)
    {
        var groups = TabGroupManager.Shared.GetActiveGroups();
        if (groups.Count == 0)
        {
            AppendLog("No active tab group to save.");
            return;
        }

        var saved = GroupPersistenceService.SaveGroup(groups[0], SaveGroupNameBox.Text);
        if (saved == null)
        {
            AppendLog("Could not capture executable paths for the active group.");
            return;
        }

        SaveGroupNameBox.Text = string.Empty;
        RenderSavedGroups();
        AppendLog($"Saved group '{saved.Name}' ({saved.Members.Count} app(s)).");
    }

    private void RenderSavedGroups()
    {
        SavedGroupsPanel.Children.Clear();
        var list = AppLock.Services.ServiceContainer.Settings.TabGroups.SavedGroups;
        if (list.Count == 0)
        {
            SavedGroupsPanel.Children.Add(new TextBlock
            {
                Text = "No saved groups yet.",
                FontSize = 11,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
            });
            return;
        }

        foreach (var g in list)
        {
            var group = g;
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var title = new TextBlock
            {
                Text = $"{group.Name} ({group.Members.Count} app(s))",
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(title, 0);

            var launchBtn = new Button { Content = "Relaunch" };
            launchBtn.Click += (_, _) =>
            {
                var logs = GroupPersistenceService.RelaunchSavedGroup(group);
                foreach (var line in logs) AppendLog(line);
            };
            Grid.SetColumn(launchBtn, 1);

            var removeBtn = new Button { Content = "Remove" };
            removeBtn.Click += (_, _) =>
            {
                AppLock.Services.ServiceContainer.Settings.TabGroups.SavedGroups.Remove(group);
                AppLock.Services.ServiceContainer.SettingsStore.Save(AppLock.Services.ServiceContainer.Settings);
                RenderSavedGroups();
            };
            Grid.SetColumn(removeBtn, 2);

            row.Children.Add(title);
            row.Children.Add(launchBtn);
            row.Children.Add(removeBtn);
            SavedGroupsPanel.Children.Add(row);
        }
    }

    private static List<string> ParseCsv(string? input)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(input)) return list;
        foreach (var part in input.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!string.IsNullOrWhiteSpace(part))
                list.Add(part);
        }
        return list;
    }

    private void RenderAccentColors()
    {
        AccentColorsPanel.Children.Clear();
        var colors = AppLock.Services.ServiceContainer.Settings.TabGroups.AccentColors;
        if (colors.Count == 0)
        {
            AccentColorsPanel.Children.Add(new TextBlock
            {
                Text = "Default Windows Blue (#0078D4) is active. Add a named color above to customize.",
                FontSize = 11,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
            });
            return;
        }

        foreach (var color in colors)
        {
            var c = color;
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var swatch = new Border
            {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(4),
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(ParseColor(c.Hex)),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(swatch, 0);

            var text = new TextBlock
            {
                Text = $"{c.Name} ({c.Hex})",
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(text, 1);

            var deleteBtn = new Button { Content = "Remove" };
            deleteBtn.Click += (_, _) =>
            {
                AppLock.Services.ServiceContainer.Settings.TabGroups.AccentColors.Remove(c);
                AppLock.Services.ServiceContainer.SettingsStore.Save(AppLock.Services.ServiceContainer.Settings);
                RenderAccentColors();
                TabGroupManager.Shared.RefreshAllAppearances();
            };
            Grid.SetColumn(deleteBtn, 2);

            row.Children.Add(swatch);
            row.Children.Add(text);
            row.Children.Add(deleteBtn);
            AccentColorsPanel.Children.Add(row);
        }
    }

    private void AddAccentColor_Click(object sender, RoutedEventArgs e)
    {
        string name = NewColorNameBox.Text?.Trim() ?? string.Empty;
        string hex = NewColorHexBox.Text?.Trim() ?? "#0078D4";
        if (string.IsNullOrWhiteSpace(name)) name = "Accent";
        if (!hex.StartsWith('#')) hex = "#" + hex;
        if (hex.Length != 7)
        {
            AppendLog("Invalid color hex. Use format #RRGGBB (e.g. #0078D4).");
            return;
        }

        AppLock.Services.ServiceContainer.Settings.TabGroups.AccentColors.Add(new NamedTabColor
        {
            Id = Guid.NewGuid().ToString("N")[..8],
            Name = name,
            Hex = hex.ToUpperInvariant()
        });
        AppLock.Services.ServiceContainer.SettingsStore.Save(AppLock.Services.ServiceContainer.Settings);
        NewColorNameBox.Text = string.Empty;
        RenderAccentColors();
        TabGroupManager.Shared.RefreshAllAppearances();
        AppendLog($"Added accent color '{name}' ({hex.ToUpperInvariant()}).");
    }

    private static Windows.UI.Color ParseColor(string hex)
    {
        try
        {
            string clean = hex.Trim().TrimStart('#');
            if (clean.Length == 6)
            {
                byte r = Convert.ToByte(clean[..2], 16);
                byte g = Convert.ToByte(clean.Substring(2, 2), 16);
                byte b = Convert.ToByte(clean.Substring(4, 2), 16);
                return Windows.UI.Color.FromArgb(255, r, g, b);
            }
        }
        catch { }
        return Windows.UI.Color.FromArgb(255, 0, 120, 212);
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        RefreshWindows();
        RefreshUiState();
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        DispatcherQueue?.TryEnqueue(RefreshUiState);
    }

    private void RefreshUiState()
    {
        _syncingToggle = true;
        try
        {
            EnabledToggle.IsOn = TabGroupManager.Shared.IsEnabled;
        }
        finally
        {
            _syncingToggle = false;
        }

        StatusSummaryText.Text = TabGroupManager.Shared.GetOthersCardSubtitle();

        int tracked = PanicRestoreService.Shared.TrackedCount;
        PanicStatusText.Text = tracked == 0
            ? "No windows are currently reparented by AppLock."
            : $"{tracked} window(s) currently reparented. Click restore to undo immediately.";

        var groups = TabGroupManager.Shared.GetActiveGroups();
        CloseAllGroupsButton.IsEnabled = groups.Count > 0;
        NoActiveGroupsText.Visibility = groups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ActiveGroupsPanel.Children.Clear();

        foreach (var group in groups)
        {
            var g = group;
            var grid = new Grid { ColumnSpacing = 8 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var label = new TextBlock
            {
                Text = $"Group {g.Id} — {g.TabCount} tab(s) ({g.Orientation}, {g.Placement})",
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 13
            };
            Grid.SetColumn(label, 0);

            var orientBtn = new Button
            {
                Content = g.Orientation == TabOrientation.Vertical ? "Horizontal" : "Vertical"
            };
            orientBtn.Click += (_, _) =>
            {
                g.ToggleOrientation();
                AppendLog($"Switched group {g.Id} to {g.Orientation} mode.");
                RefreshUiState();
            };
            Grid.SetColumn(orientBtn, 1);

            var ungroupBtn = new Button { Content = "Ungroup" };
            ungroupBtn.Click += (_, _) =>
            {
                g.Dispose();
                AppendLog($"Ungrouped group {g.Id} and restored its windows.");
                RefreshWindows();
            };
            Grid.SetColumn(ungroupBtn, 2);

            grid.Children.Add(label);
            grid.Children.Add(orientBtn);
            grid.Children.Add(ungroupBtn);
            ActiveGroupsPanel.Children.Add(grid);
        }
    }

    private void RefreshWindows()
    {
        _candidates = _reparenting.EnumerateCandidateWindows();
        FirstWindowCombo.Items.Clear();
        SecondWindowCombo.Items.Clear();

        foreach (var win in _candidates)
        {
            FirstWindowCombo.Items.Add(win.DisplayText);
            SecondWindowCombo.Items.Add(win.DisplayText);
        }

        if (_candidates.Count > 0) FirstWindowCombo.SelectedIndex = 0;
        if (_candidates.Count > 1) SecondWindowCombo.SelectedIndex = 1;
    }

    private void AppendLog(string line)
    {
        string timestamp = DateTime.Now.ToString("HH:mm:ss");
        _log.AppendLine($"[{timestamp}] {line}");
        ActivityLogBox.Text = _log.ToString();
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        if (Frame.CanGoBack) Frame.GoBack();
        else Frame.Navigate(typeof(OthersPage));
    }

    private void EnabledToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_isLoaded || _syncingToggle) return;
        TabGroupManager.Shared.IsEnabled = EnabledToggle.IsOn;
        AppendLog(EnabledToggle.IsOn
            ? "Tab Groups enabled (window tracking hook started)."
            : "Tab Groups disabled — all windows restored.");
        RefreshUiState();
        RefreshWindows();
    }

    private void RefreshWindowsButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshWindows();
        AppendLog($"Refreshed window list: {_candidates.Count} candidate top-level window(s).");
    }

    private void CreateGroupButton_Click(object sender, RoutedEventArgs e)
    {
        int i1 = FirstWindowCombo.SelectedIndex;
        int i2 = SecondWindowCombo.SelectedIndex;

        if (i1 < 0 || i1 >= _candidates.Count || i2 < 0 || i2 >= _candidates.Count)
        {
            AppendLog("Select two valid running windows first.");
            return;
        }

        if (i1 == i2)
        {
            AppendLog("Select two different windows.");
            return;
        }

        var (_, logs) = TabGroupManager.Shared.CreateGroup(new[] { _candidates[i1], _candidates[i2] });
        foreach (var line in logs) AppendLog(line);
        RefreshUiState();
    }

    private void CloseAllGroupsButton_Click(object sender, RoutedEventArgs e)
    {
        int restored = TabGroupManager.Shared.RestoreAllAndStop();
        AppendLog($"Ungrouped all active groups: restored {restored} window(s).");
        RefreshUiState();
        RefreshWindows();
    }

    private void PanicRestoreButton_Click(object sender, RoutedEventArgs e)
    {
        int restored = TabGroupManager.Shared.DisableAndRestoreAll();
        AppendLog($"PANIC RESTORE executed: Tab Groups disabled, restored {restored} tracked window(s).");
        RefreshUiState();
        RefreshWindows();
    }
}
