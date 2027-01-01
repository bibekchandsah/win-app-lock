using System;
using System.Collections.Generic;
using System.Text;
using AppLock.Models.TabGroups;
using AppLock.Services.TabGroups;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;

namespace AppLock.Views.TabGroups;

public sealed partial class TabGroupsPage : Page
{
    private readonly WindowReparentingService _reparenting = new();
    private readonly StringBuilder _log = new();
    private List<CandidateWindowInfo> _candidates = new();
    private List<string> _pickerProcessNames = new();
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
        LoadAdvancedSettings();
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
            DragCancelModifierToggle.IsOn = s.DragCancelWithModifier;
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
            MiddleClickCombo == null || WholeWindowDropToggle == null ||
            DragCancelModifierToggle == null || SameAppOnlyToggle == null) return;
        var s = AppLock.Services.ServiceContainer.Settings.TabGroups;
        if (DragModeCombo.SelectedIndex >= 0) s.DragGroupMode = (DragGroupMode)DragModeCombo.SelectedIndex;
        if (DragDelayCombo.SelectedIndex >= 0) s.DragDelayThreshold = (DragDelay)DragDelayCombo.SelectedIndex;
        if (CloseBehaviorCombo.SelectedIndex >= 0) s.CloseBehavior = (CloseBehavior)CloseBehaviorCombo.SelectedIndex;
        if (MiddleClickCombo.SelectedIndex >= 0) s.MiddleClickTab = (MiddleClickTabAction)MiddleClickCombo.SelectedIndex;
        s.UseWholeWindowAsDropTarget = WholeWindowDropToggle.IsOn;
        s.DragCancelWithModifier = DragCancelModifierToggle.IsOn;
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
            TabGroupRulesEngine.EnsureDefaultBlockList(s);
            BackgroundBarToggle.IsOn = s.BackgroundBar;
            TallerTabsToggle.IsOn = s.TallerTabs;
            UpdateOptionCards();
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
        if (BackgroundBarToggle == null || TallerTabsToggle == null) return;
        var s = AppLock.Services.ServiceContainer.Settings.TabGroups;
        s.BackgroundBar = BackgroundBarToggle.IsOn;
        s.TallerTabs = TallerTabsToggle.IsOn;
        AppLock.Services.ServiceContainer.SettingsStore.Save(AppLock.Services.ServiceContainer.Settings);
        TabGroupManager.Shared.RefreshAllAppearances();
    }

    private void AppearanceSetting_Toggled(object sender, RoutedEventArgs e) => SaveAppearanceSettings();

    private void LoadAdvancedSettings()
    {
        _syncingSettings = true;
        try
        {
            var s = AppLock.Services.ServiceContainer.Settings.TabGroups;
            CloseButtonsCombo.SelectedIndex = (int)s.TabCloseButtons;
            HideSingleTabToggle.IsOn = s.HideSingleTab;
            ShowTabIconsToggle.IsOn = s.ShowTabIcons;
            VariableTabWidthToggle.IsOn = s.VariableTabWidth;
            HideCaptionTextToggle.IsOn = s.HideCaptionText;
            ShowPreviewOnHoverToggle.IsOn = s.ShowPreviewOnHover;
            ShowHoverBarToggle.IsOn = s.ShowHoverBar;
            ShowCloseAllButtonToggle.IsOn = s.ShowCloseAllButton;
            SquareTabsToggle.IsOn = s.SquareTabs;
            HideNewTabArrowToggle.IsOn = s.HideNewTabArrow;
            DisableTabAnimationsToggle.IsOn = s.DisableTabAnimations;
            HideIntegratedUnderlineToggle.IsOn = s.HideIntegratedUnderline;
        }
        finally
        {
            _syncingSettings = false;
        }
    }

    private void SaveAdvancedSettings()
    {
        if (!_isLoaded || _syncingSettings) return;
        if (CloseButtonsCombo == null || HideSingleTabToggle == null || ShowTabIconsToggle == null ||
            VariableTabWidthToggle == null || HideCaptionTextToggle == null || ShowPreviewOnHoverToggle == null ||
            ShowCloseAllButtonToggle == null || SquareTabsToggle == null ||
            HideNewTabArrowToggle == null || DisableTabAnimationsToggle == null || HideIntegratedUnderlineToggle == null ||
            ShowHoverBarToggle == null)
            return;

        var s = AppLock.Services.ServiceContainer.Settings.TabGroups;
        if (CloseButtonsCombo.SelectedIndex >= 0) s.TabCloseButtons = (CloseButtonMode)CloseButtonsCombo.SelectedIndex;
        s.HideSingleTab = HideSingleTabToggle.IsOn;
        s.ShowTabIcons = ShowTabIconsToggle.IsOn;
        s.VariableTabWidth = VariableTabWidthToggle.IsOn;
        s.HideCaptionText = HideCaptionTextToggle.IsOn;
        s.ShowPreviewOnHover = ShowPreviewOnHoverToggle.IsOn;
        s.ShowHoverBar = ShowHoverBarToggle.IsOn;
        s.ShowCloseAllButton = ShowCloseAllButtonToggle.IsOn;
        s.SquareTabs = SquareTabsToggle.IsOn;
        s.HideNewTabArrow = HideNewTabArrowToggle.IsOn;
        s.DisableTabAnimations = DisableTabAnimationsToggle.IsOn;
        s.HideIntegratedUnderline = HideIntegratedUnderlineToggle.IsOn;
        AppLock.Services.ServiceContainer.SettingsStore.Save(AppLock.Services.ServiceContainer.Settings);
        TabGroupManager.Shared.RefreshAllAppearances();
    }

    private void AdvancedSetting_Changed(object sender, SelectionChangedEventArgs e) => SaveAdvancedSettings();
    private void AdvancedSetting_Toggled(object sender, RoutedEventArgs e) => SaveAdvancedSettings();

    private void UpdateOptionCards()
    {
        var s = AppLock.Services.ServiceContainer.Settings.TabGroups;
        StyleOption(PlacementAboveButton, PlacementAboveCheck, s.DefaultPlacement == TabPlacement.Above);
        StyleOption(PlacementIntegratedButton, PlacementIntegratedCheck, s.DefaultPlacement == TabPlacement.Integrated);
        StyleOption(NativeTabsReplaceButton, NativeTabsReplaceCheck, s.NativeTabs == NativeTabHandling.Replace);
        StyleOption(NativeTabsKeepButton, NativeTabsKeepCheck, s.NativeTabs == NativeTabHandling.KeepBoth);
        StyleOption(VisibilityAlwaysButton, VisibilityAlwaysCheck, s.Visibility == TabVisibility.AlwaysVisible);
        StyleOption(VisibilityActiveButton, VisibilityActiveCheck, s.Visibility == TabVisibility.ShowOnActive);
        StyleOption(VisibilityMaximizedButton, VisibilityMaximizedCheck, s.Visibility == TabVisibility.HideWhenMaximized);
        StyleOption(VisibilityHideButton, VisibilityHideCheck, s.Visibility == TabVisibility.AlwaysHide);
    }

    private static void StyleOption(Button? button, FontIcon? check, bool selected)
    {
        if (button == null || check == null) return;
        check.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        var res = Application.Current.Resources;
        if (selected)
        {
            button.BorderThickness = new Thickness(2);
            if (res.TryGetValue("AccentFillColorDefaultBrush", out object? accent) && accent is Brush accentBrush)
                button.BorderBrush = accentBrush;
            if (res.TryGetValue("CardBackgroundFillColorDefaultBrush", out object? selectedBg) && selectedBg is Brush selectedBrush)
                button.Background = selectedBrush;
        }
        else
        {
            button.BorderThickness = new Thickness(1);
            if (res.TryGetValue("CardStrokeColorDefaultBrush", out object? border) && border is Brush borderBrush)
                button.BorderBrush = borderBrush;
            if (res.TryGetValue("CardBackgroundFillColorSecondaryBrush", out object? normalBg) && normalBg is Brush normalBrush)
                button.Background = normalBrush;
        }
    }

    private void AppendAppearanceLog(string line)
    {
        AppendLog(line);
    }

    private void PlacementOption_Click(object sender, RoutedEventArgs e)
    {
        if (!_isLoaded || _syncingSettings) return;
        if (sender is not Button button || button.Tag is not string tag) return;
        var s = AppLock.Services.ServiceContainer.Settings.TabGroups;
        s.DefaultPlacement = string.Equals(tag, "Integrated", StringComparison.OrdinalIgnoreCase)
            ? TabPlacement.Integrated
            : TabPlacement.Above;
        AppLock.Services.ServiceContainer.SettingsStore.Save(AppLock.Services.ServiceContainer.Settings);
        UpdateOptionCards();
        TabGroupManager.Shared.RefreshAllAppearances();
        AppendAppearanceLog($"Default tab placement set to {tag}.");
    }

    private void NativeTabsOption_Click(object sender, RoutedEventArgs e)
    {
        if (!_isLoaded || _syncingSettings) return;
        if (sender is not Button button || button.Tag is not string tag) return;
        var s = AppLock.Services.ServiceContainer.Settings.TabGroups;
        s.NativeTabs = string.Equals(tag, "Replace", StringComparison.OrdinalIgnoreCase)
            ? NativeTabHandling.Replace
            : NativeTabHandling.KeepBoth;
        if (s.NativeTabs == NativeTabHandling.Replace)
        {
            s.BlockedAppIds.RemoveAll(b =>
                string.Equals(b?.Trim(), "explorer", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(b?.Trim(), "notepad", StringComparison.OrdinalIgnoreCase));
            if (BlockedAppsBox != null)
                BlockedAppsBox.Text = string.Join(", ", s.BlockedAppIds);
        }
        AppLock.Services.ServiceContainer.SettingsStore.Save(AppLock.Services.ServiceContainer.Settings);
        UpdateOptionCards();
        TabGroupManager.Shared.RefreshAllAppearances();
        AppendAppearanceLog(s.NativeTabs == NativeTabHandling.Replace
            ? "File Explorer / Notepad tabs: replace mode (integrated when safe)."
            : "File Explorer / Notepad tabs: keep both (native tabs stay visible).");
    }

    private void VisibilityOption_Click(object sender, RoutedEventArgs e)
    {
        if (!_isLoaded || _syncingSettings) return;
        if (sender is not Button button || button.Tag is not string tag) return;
        if (!Enum.TryParse(tag, out TabVisibility visibility)) return;
        var s = AppLock.Services.ServiceContainer.Settings.TabGroups;
        s.Visibility = visibility;
        AppLock.Services.ServiceContainer.SettingsStore.Save(AppLock.Services.ServiceContainer.Settings);
        UpdateOptionCards();
        TabGroupManager.Shared.RefreshAllAppearances();
        AppendAppearanceLog($"Tab bar visibility set to {visibility}.");
    }

    private void LoadVerticalSettings()
    {
        _syncingSettings = true;
        try
        {
            var s = AppLock.Services.ServiceContainer.Settings.TabGroups;
            DefaultOrientationCombo.SelectedIndex = (int)s.DefaultOrientation;
            VerticalDockSideCombo.SelectedIndex = (int)s.VerticalDockSide;
            VerticalWidthSlider.Value = Math.Clamp(s.VerticalSidebarWidth, 160, 420);
            VerticalWidthValueText.Text = $"{(int)VerticalWidthSlider.Value} px";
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
    private void VerticalWidthSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (VerticalWidthValueText != null)
        {
            VerticalWidthValueText.Text = $"{(int)Math.Round(e.NewValue)} px";
        }
        SaveVerticalSettings();
    }

    private void LoadTaskbarHotkeySettings()
    {
        _syncingSettings = true;
        try
        {
            var s = AppLock.Services.ServiceContainer.Settings.TabGroups;
            UpdateTaskbarCards();
            if (!s.CycleHotkeyDefaultMigrated)
            {
                s.CycleHotkeyDefaultMigrated = true;
                if (string.IsNullOrWhiteSpace(s.CycleHotkey) ||
                    string.Equals(s.CycleHotkey.Trim(), "Win+`", StringComparison.OrdinalIgnoreCase))
                {
                    s.CycleHotkey = "Ctrl+Tab";
                }
                AppLock.Services.ServiceContainer.SettingsStore.Save(AppLock.Services.ServiceContainer.Settings);
            }
            CycleHotkeyBox.Text = string.IsNullOrWhiteSpace(s.CycleHotkey) ? "Ctrl+Tab" : s.CycleHotkey;
            RenameHotkeyBox.Text = string.IsNullOrWhiteSpace(s.RenameTabHotkey) ? "Ctrl+Shift+F1" : s.RenameTabHotkey;
        }
        finally
        {
            _syncingSettings = false;
        }
    }

    private void SaveTaskbarHotkeySettings()
    {
        if (!_isLoaded || _syncingSettings) return;
        if (CycleHotkeyBox == null || RenameHotkeyBox == null) return;
        var s = AppLock.Services.ServiceContainer.Settings.TabGroups;
        s.CycleHotkey = CycleHotkeyBox.Text?.Trim() ?? "Ctrl+Tab";
        s.RenameTabHotkey = RenameHotkeyBox.Text?.Trim() ?? "Ctrl+Shift+F1";
        AppLock.Services.ServiceContainer.SettingsStore.Save(AppLock.Services.ServiceContainer.Settings);
        TabGroupManager.Shared.RefreshAllAppearances();
    }

    private void HotkeyBox_TextChanged(object sender, TextChangedEventArgs e) => SaveTaskbarHotkeySettings();

    private void UpdateTaskbarCards()
    {
        var s = AppLock.Services.ServiceContainer.Settings.TabGroups;
        StyleOption(TaskbarShowAllButton, TaskbarShowAllCheck, s.TaskbarButtons == TaskbarButtonMode.ShowAll);
        StyleOption(TaskbarActiveOnlyButton, TaskbarActiveOnlyCheck, s.TaskbarButtons == TaskbarButtonMode.ShowActiveOnly);
        StyleOption(TaskbarCombinedButton, TaskbarCombinedCheck, s.TaskbarButtons == TaskbarButtonMode.ShowCombined);
    }

    private void TaskbarModeOption_Click(object sender, RoutedEventArgs e)
    {
        if (!_isLoaded || _syncingSettings) return;
        if (sender is not Button button || button.Tag is not string tag) return;
        if (!Enum.TryParse(tag, out TaskbarButtonMode mode)) return;
        var s = AppLock.Services.ServiceContainer.Settings.TabGroups;
        s.TaskbarButtons = mode;
        AppLock.Services.ServiceContainer.SettingsStore.Save(AppLock.Services.ServiceContainer.Settings);
        UpdateTaskbarCards();
        TabGroupManager.Shared.RefreshAllAppearances();
        AppendLog($"Taskbar button mode set to {mode}.");
    }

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
            RenderCustomRules();
            RenderSavedGroups();
        }
        finally
        {
            _syncingSettings = false;
        }
    }

    private void RenderCustomRules()
    {
        if (CustomRulesPanel == null) return;
        CustomRulesPanel.Children.Clear();
        var rules = AppLock.Services.ServiceContainer.Settings.TabGroups.CustomRules;
        if (rules.Count == 0)
        {
            CustomRulesPanel.Children.Add(new TextBlock
            {
                Text = "No custom rules yet.",
                FontSize = 11.5,
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
            });
            return;
        }

        foreach (var rule in rules)
        {
            var r = rule;
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            string apps = r.AppIds.Count == 0 ? "(blank catch-all)" : string.Join(", ", r.AppIds);
            string flags = r.NeverGroup
                ? "Never group"
                : (r.AlwaysGroupTogether ? "Always group together" : "No action");
            if (r.NeverGroup && r.AlwaysGroupTogether) flags = "Never group (wins over always)";
            string displayName = string.IsNullOrWhiteSpace(r.Name) ? "Rule" : r.Name;
            var text = new TextBlock
            {
                Text = $"{displayName}: {apps} — {flags}",
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"]
            };
            Grid.SetColumn(text, 0);

            var remove = new Button { Content = "Remove" };
            remove.Click += (_, _) =>
            {
                AppLock.Services.ServiceContainer.Settings.TabGroups.CustomRules.Remove(r);
                AppLock.Services.ServiceContainer.SettingsStore.Save(AppLock.Services.ServiceContainer.Settings);
                RenderCustomRules();
                RefreshWindows();
                AppendLog($"Removed custom rule '{displayName}'.");
            };
            Grid.SetColumn(remove, 1);

            row.Children.Add(text);
            row.Children.Add(remove);
            CustomRulesPanel.Children.Add(row);
        }
    }

    private void AddCustomRule_Click(object sender, RoutedEventArgs e)
    {
        if (!_isLoaded || _syncingSettings) return;
        if (NewRuleNameBox == null || NewRuleAppsBox == null ||
            NewRuleAlwaysGroupToggle == null || NewRuleNeverGroupToggle == null) return;
        var s = AppLock.Services.ServiceContainer.Settings.TabGroups;
        var apps = ParseCsv(NewRuleAppsBox.Text);
        if (apps.Count == 0 && !s.AllowBlankCatchAllRules)
        {
            AppendLog("Blank catch-all rules are off. Turn on 'Allow blank catch-all rules' first.");
            return;
        }
        bool always = NewRuleAlwaysGroupToggle.IsOn;
        bool never = NewRuleNeverGroupToggle.IsOn;
        if (!always && !never)
        {
            AppendLog("Turn on 'Always group together' or 'Never group' for the rule.");
            return;
        }

        string name = (NewRuleNameBox.Text ?? string.Empty).Trim();
        if (name.Length == 0) name = $"Rule {s.CustomRules.Count + 1}";
        s.CustomRules.Add(new TabGroupRule
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name,
            AppIds = apps,
            AlwaysGroupTogether = always,
            NeverGroup = never
        });
        AppLock.Services.ServiceContainer.SettingsStore.Save(AppLock.Services.ServiceContainer.Settings);
        RenderCustomRules();
        RefreshWindows();
        NewRuleNameBox.Text = string.Empty;
        NewRuleAppsBox.Text = string.Empty;
        NewRuleAlwaysGroupToggle.IsOn = false;
        NewRuleNeverGroupToggle.IsOn = false;
        AppendLog(apps.Count == 0
            ? $"Added blank catch-all rule '{name}'."
            : $"Added custom rule '{name}' ({apps.Count} app(s)).");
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
        RenderCustomRules();
        RefreshWindows();
        AppendLog(s.AllowBlankCatchAllRules
            ? "Blank catch-all rules are allowed."
            : "Blank catch-all rules are blocked.");
    }

    private void AddBlockedAppFromPicker_Click(object sender, RoutedEventArgs e)
    {
        AddProcessFromPicker(BlockAppPickerCombo, BlockedAppsBox, "blocked");
    }

    private void AddAllowedAppFromPicker_Click(object sender, RoutedEventArgs e)
    {
        AddProcessFromPicker(AllowAppPickerCombo, AllowedAppsBox, "allowed");
    }

    private void AddProcessFromPicker(ComboBox picker, TextBox targetBox, string listLabel)
    {
        int idx = picker.SelectedIndex;
        if (idx < 0 || idx >= _pickerProcessNames.Count)
        {
            AppendLog($"Pick a running app from the {listLabel} dropdown first.");
            return;
        }

        string procName = _pickerProcessNames[idx];
        var existing = ParseCsv(targetBox.Text);
        if (existing.Exists(p => string.Equals(p, procName, StringComparison.OrdinalIgnoreCase)))
        {
            AppendLog($"'{procName}' is already in the {listLabel} list.");
            return;
        }

        existing.Add(procName);
        targetBox.Text = string.Join(", ", existing);
        AppendLog($"Added '{procName}' to the {listLabel} list.");
    }

    private async void SaveListsButton_Click(object sender, RoutedEventArgs e)
    {
        SaveAppLists(log: true);
        if (SaveListsButton == null) return;
        SaveListsButton.Content = "Saved";
        await System.Threading.Tasks.Task.Delay(1500);
        if (_isLoaded && SaveListsButton != null)
            SaveListsButton.Content = "Save block/allow lists";
    }

    private async void RefreshActiveGroups_Click(object sender, RoutedEventArgs e)
    {
        RefreshWindows();
        RefreshUiState();
        RenderSavedGroups();
        if (RefreshActiveGroupsButton == null) return;
        RefreshActiveGroupsButton.Content = "Refreshed";
        await System.Threading.Tasks.Task.Delay(1500);
        if (_isLoaded && RefreshActiveGroupsButton != null)
            RefreshActiveGroupsButton.Content = "Refresh";
    }

    private void ListsTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SaveAppLists(log: false);
    }

    private void SaveAppLists(bool log)
    {
        if (!_isLoaded || _syncingSettings) return;
        if (BlockedAppsBox == null || AllowedAppsBox == null) return;
        var s = AppLock.Services.ServiceContainer.Settings.TabGroups;
        s.BlockedAppIds = ParseCsv(BlockedAppsBox.Text);
        s.AllowedAppIdsOnly = ParseCsv(AllowedAppsBox.Text);
        AppLock.Services.ServiceContainer.SettingsStore.Save(AppLock.Services.ServiceContainer.Settings);
        RefreshWindows();
        if (log)
            AppendLog($"Saved lists: {s.BlockedAppIds.Count} blocked, {s.AllowedAppIdsOnly.Count} allowed.");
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
            var card = new Border
            {
                Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
                BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 10, 12, 10)
            };

            var stack = new StackPanel { Spacing = 6 };
            var headerRow = new Grid { ColumnSpacing = 8 };
            headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var title = new TextBlock
            {
                Text = $"{group.Name} ({group.Members.Count} app(s), {group.Orientation})",
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(title, 0);

            var launchBtn = new Button { Content = "Relaunch & Group" };
            launchBtn.Click += async (_, _) =>
            {
                launchBtn.IsEnabled = false;
                try
                {
                    var logs = await GroupPersistenceService.RelaunchSavedGroupAsync(group);
                    foreach (var line in logs) AppendLog(line);
                }
                finally
                {
                    launchBtn.IsEnabled = true;
                }
            };
            Grid.SetColumn(launchBtn, 1);

            var editPanel = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed };
            var editBtn = new Button { Content = "Edit" };
            editBtn.Click += (_, _) =>
            {
                editPanel.Visibility = editPanel.Visibility == Visibility.Visible
                    ? Visibility.Collapsed
                    : Visibility.Visible;
                editBtn.Content = editPanel.Visibility == Visibility.Visible ? "Close" : "Edit";
            };
            Grid.SetColumn(editBtn, 2);

            var removeBtn = new Button { Content = "Remove" };
            removeBtn.Click += (_, _) =>
            {
                AppLock.Services.ServiceContainer.Settings.TabGroups.SavedGroups.Remove(group);
                AppLock.Services.ServiceContainer.SettingsStore.Save(AppLock.Services.ServiceContainer.Settings);
                RenderSavedGroups();
            };
            Grid.SetColumn(removeBtn, 3);

            headerRow.Children.Add(title);
            headerRow.Children.Add(launchBtn);
            headerRow.Children.Add(editBtn);
            headerRow.Children.Add(removeBtn);
            stack.Children.Add(headerRow);

            var orderedMembers = group.Members.OrderBy(m => m.TabOrder).ToList();
            var details = orderedMembers.Select(m =>
            {
                string proc = System.IO.Path.GetFileNameWithoutExtension(m.ProcessPath);
                string label = !string.IsNullOrWhiteSpace(m.CustomTitle) ? $"{m.CustomTitle} ({proc})" : proc;
                if (GroupPersistenceService.IsBrowserProcess(proc))
                {
                    var urls = GroupPersistenceService.GetEffectiveUrls(m);
                    if (urls.Count > 1) return $"• {label} — {urls.Count} tab(s): {string.Join(", ", urls)}";
                    if (urls.Count == 1) return $"• {label} — {urls[0]}";
                    return $"• {label} — (no URL saved — click Edit to add)";
                }
                if (GroupPersistenceService.IsExplorerProcess(proc))
                {
                    var paths = GroupPersistenceService.GetEffectiveUrls(m);
                    if (paths.Count > 1) return $"• {label} — {paths.Count} folder(s): {string.Join(", ", paths)}";
                    if (paths.Count == 1) return $"• {label} — {paths[0]}";
                    return $"• {label} — (no folder path saved — click Edit to add)";
                }
                return string.IsNullOrWhiteSpace(m.TargetPath) ? $"• {label}" : $"• {label} — {m.TargetPath}";
            });
            stack.Children.Add(new TextBlock
            {
                Text = string.Join("\n", details),
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
            });

            var editors = new List<(SavedGroupMember Member, List<TextBox> ItemBoxes, TextBox? SingleBox, bool IsBrowser, bool IsExplorer)>();
            foreach (var member in orderedMembers)
            {
                string proc = System.IO.Path.GetFileNameWithoutExtension(member.ProcessPath);
                bool isBrowser = GroupPersistenceService.IsBrowserProcess(proc);
                bool isExplorer = GroupPersistenceService.IsExplorerProcess(proc);
                string header = isBrowser
                    ? $"{proc} — URLs (each tab in its own row)"
                    : isExplorer
                        ? $"{proc} — Folder paths (each folder in its own row)"
                        : $"{proc} — Optional path or arguments";

                editPanel.Children.Add(new TextBlock
                {
                    Text = header,
                    FontSize = 11,
                    Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
                });

                if (isBrowser || isExplorer)
                {
                    var itemsPanel = new StackPanel { Spacing = 6 };
                    var itemBoxes = new List<TextBox>();

                    void AddEntryRow(string initialValue)
                    {
                        var entryRow = new Grid { ColumnSpacing = 6 };
                        entryRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        entryRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                        var tb = new TextBox
                        {
                            Text = initialValue,
                            PlaceholderText = isBrowser ? "https://example.com" : @"D:\Projects"
                        };
                        Grid.SetColumn(tb, 0);

                        var delBtn = new Button { Content = "×", Padding = new Thickness(8, 4, 8, 4) };
                        delBtn.Click += (_, _) =>
                        {
                            itemBoxes.Remove(tb);
                            itemsPanel.Children.Remove(entryRow);
                        };
                        Grid.SetColumn(delBtn, 1);

                        entryRow.Children.Add(tb);
                        entryRow.Children.Add(delBtn);
                        itemBoxes.Add(tb);
                        itemsPanel.Children.Add(entryRow);
                    }

                    var existingItems = GroupPersistenceService.GetEffectiveUrls(member);
                    if (existingItems.Count == 0)
                        AddEntryRow(string.Empty);
                    else
                        foreach (var item in existingItems)
                            AddEntryRow(item);

                    editPanel.Children.Add(itemsPanel);

                    var addRowBtn = new Button
                    {
                        Content = isBrowser ? "+ Add URL" : "+ Add folder path",
                        HorizontalAlignment = HorizontalAlignment.Left
                    };
                    addRowBtn.Click += (_, _) => AddEntryRow(string.Empty);
                    editPanel.Children.Add(addRowBtn);

                    editors.Add((member, itemBoxes, null, isBrowser, isExplorer));
                }
                else
                {
                    var box = new TextBox
                    {
                        Text = string.IsNullOrWhiteSpace(member.TargetPath) ? member.Arguments : member.TargetPath,
                        PlaceholderText = "Optional path or command-line args"
                    };
                    editors.Add((member, new List<TextBox>(), box, false, false));
                    editPanel.Children.Add(box);
                }
            }

            var saveEditsBtn = new Button { Content = "Save changes", HorizontalAlignment = HorizontalAlignment.Left };
            saveEditsBtn.Click += (_, _) =>
            {
                foreach (var (member, itemBoxes, singleBox, isBrowser, isExplorer) in editors)
                {
                    if (isBrowser)
                    {
                        var urls = itemBoxes
                            .Select(tb => (tb.Text ?? string.Empty).Trim())
                            .Where(u => !string.IsNullOrWhiteSpace(u))
                            .Select(u => GroupPersistenceService.NormalizeBrowserUrl(u) ?? u)
                            .ToList();
                        string procName = System.IO.Path.GetFileNameWithoutExtension(member.ProcessPath);
                        member.TargetUrls = urls;
                        member.TargetPath = urls.FirstOrDefault() ?? string.Empty;
                        member.Arguments = urls.Count > 0 ? GroupPersistenceService.BuildBrowserArgumentsPublic(procName, urls) : string.Empty;
                    }
                    else if (isExplorer)
                    {
                        var paths = itemBoxes
                            .Select(tb => (tb.Text ?? string.Empty).Trim().Trim('"'))
                            .Where(p => !string.IsNullOrWhiteSpace(p))
                            .ToList();
                        member.TargetUrls = paths;
                        member.TargetPath = paths.FirstOrDefault() ?? string.Empty;
                        member.Arguments = paths.Count > 0 ? GroupPersistenceService.BuildExplorerArgumentsPublic(paths[0]) : string.Empty;
                    }
                    else
                    {
                        string val = (singleBox?.Text ?? string.Empty).Trim();
                        member.TargetPath = val;
                        member.Arguments = val;
                    }
                }
                AppLock.Services.ServiceContainer.SettingsStore.Save(AppLock.Services.ServiceContainer.Settings);
                AppendLog($"Updated saved group '{group.Name}'.");
                RenderSavedGroups();
            };
            editPanel.Children.Add(saveEditsBtn);
            stack.Children.Add(editPanel);

            card.Child = stack;
            SavedGroupsPanel.Children.Add(card);
        }
    }

    private static List<string> ParseCsv(string? input)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(input)) return list;
        foreach (var part in input.Split(new[] { ',', ';', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!string.IsNullOrWhiteSpace(part))
                list.Add(part.Trim());
        }
        return list;
    }

    private void RenderAccentColors()
    {
        AccentColorsPanel.Children.Clear();
        var s = AppLock.Services.ServiceContainer.Settings.TabGroups;
        var colors = s.AccentColors;
        string? selectedId = s.SelectedAccentColorId;
        bool usingSystem = string.IsNullOrWhiteSpace(selectedId) || !colors.Exists(c => c.Id == selectedId);

        // Built-in "System PC accent" row so users can always switch back without deleting custom colors.
        var systemAccent = MainWindow.GetWindowAccentColor();
        AccentColorsPanel.Children.Add(BuildAccentColorRow(
            swatchColor: systemAccent,
            label: "Windows PC accent (default)",
            isSelected: usingSystem,
            onSelect: () =>
            {
                s.SelectedAccentColorId = null;
                AppLock.Services.ServiceContainer.SettingsStore.Save(AppLock.Services.ServiceContainer.Settings);
                RenderAccentColors();
                TabGroupManager.Shared.RefreshAllAppearances();
            },
            onRemove: null));

        foreach (var color in colors)
        {
            var c = color;
            bool isSelected = !usingSystem && c.Id == selectedId;
            AccentColorsPanel.Children.Add(BuildAccentColorRow(
                swatchColor: ParseColor(c.Hex),
                label: $"{c.Name} ({c.Hex})",
                isSelected: isSelected,
                onSelect: () =>
                {
                    s.SelectedAccentColorId = c.Id;
                    AppLock.Services.ServiceContainer.SettingsStore.Save(AppLock.Services.ServiceContainer.Settings);
                    RenderAccentColors();
                    TabGroupManager.Shared.RefreshAllAppearances();
                    AppendLog($"Selected accent color '{c.Name}' ({c.Hex}).");
                },
                onRemove: () =>
                {
                    bool wasSelected = s.SelectedAccentColorId == c.Id;
                    s.AccentColors.Remove(c);
                    if (wasSelected) s.SelectedAccentColorId = null;
                    AppLock.Services.ServiceContainer.SettingsStore.Save(AppLock.Services.ServiceContainer.Settings);
                    RenderAccentColors();
                    TabGroupManager.Shared.RefreshAllAppearances();
                }));
        }
    }

    private static UIElement BuildAccentColorRow(
        Windows.UI.Color swatchColor,
        string label,
        bool isSelected,
        Action onSelect,
        Action? onRemove)
    {
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var radio = new RadioButton
        {
            GroupName = "TabGroupsAccentColor",
            IsChecked = isSelected,
            MinWidth = 0,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center
        };
        radio.Click += (_, _) => onSelect();
        Grid.SetColumn(radio, 0);

        var swatch = new Border
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(4),
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(swatchColor),
            BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[isSelected ? "TextFillColorPrimaryBrush" : "CardStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(isSelected ? 1.5 : 1),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(swatch, 1);

        var text = new TextBlock
        {
            Text = isSelected ? $"{label} — Active" : label,
            FontSize = 12,
            FontWeight = isSelected ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(text, 2);

        row.Children.Add(radio);
        row.Children.Add(swatch);
        row.Children.Add(text);

        if (onRemove != null)
        {
            var deleteBtn = new Button { Content = "Remove" };
            deleteBtn.Click += (_, _) => onRemove();
            Grid.SetColumn(deleteBtn, 4);
            row.Children.Add(deleteBtn);
        }

        var container = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 6, 10, 6),
            Background = isSelected
                ? (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["ControlFillColorSecondaryBrush"]
                : new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0)),
            BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[isSelected ? "AccentFillColorDefaultBrush" : "DividerStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(1),
            Child = row
        };
        container.Tapped += (_, e) =>
        {
            if (e.OriginalSource is Button) return;
            onSelect();
        };
        return container;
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

        var added = new NamedTabColor
        {
            Id = Guid.NewGuid().ToString("N")[..8],
            Name = name,
            Hex = hex.ToUpperInvariant()
        };
        var s = AppLock.Services.ServiceContainer.Settings.TabGroups;
        s.AccentColors.Add(added);
        s.SelectedAccentColorId = added.Id;
        AppLock.Services.ServiceContainer.SettingsStore.Save(AppLock.Services.ServiceContainer.Settings);
        NewColorNameBox.Text = string.Empty;
        RenderAccentColors();
        TabGroupManager.Shared.RefreshAllAppearances();
        AppendLog($"Added and selected accent color '{name}' ({hex.ToUpperInvariant()}).");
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
        RenderSavedGroups();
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

        _syncingSettings = true;
        try
        {
            if (VerticalPinnedToggle != null)
                VerticalPinnedToggle.IsOn = AppLock.Services.ServiceContainer.Settings.TabGroups.VerticalPinned;
        }
        finally
        {
            _syncingSettings = false;
        }

        StatusSummaryText.Text = TabGroupManager.Shared.GetOthersCardSubtitle();

        int tracked = PanicRestoreService.Shared.TrackedCount;
        PanicStatusText.Text = tracked == 0
            ? "No windows are currently reparented by AppLock."
            : $"{tracked} window(s) currently reparented. Click restore to undo immediately.";

        var groups = TabGroupManager.Shared.GetActiveGroups();
        CloseAllGroupsButton.IsEnabled = groups.Count > 0;
        RestoreAllWindowsButton.IsEnabled = groups.Count > 0 || tracked > 0;
        NoActiveGroupsText.Visibility = groups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ActiveGroupsPanel.Children.Clear();

        foreach (var group in groups)
        {
            var g = group;
            var card = new Border
            {
                Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
                BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 10, 12, 10)
            };

            var stack = new StackPanel { Spacing = 8 };

            var headerRow = new Grid { ColumnSpacing = 8 };
            headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var label = new TextBlock
            {
                Text = $"Group {g.Id} — {g.TabCount} tab(s) ({g.Orientation}, {g.Placement})",
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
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

            headerRow.Children.Add(label);
            headerRow.Children.Add(orientBtn);
            headerRow.Children.Add(ungroupBtn);
            stack.Children.Add(headerRow);

            var contents = g.Tabs.Select(t =>
            {
                string title = !string.IsNullOrWhiteSpace(t.CustomTitle) ? t.CustomTitle! : t.WindowTitle;
                if (string.IsNullOrWhiteSpace(title)) return $"• {t.ProcessName}";
                return $"• {title} ({t.ProcessName})";
            });
            stack.Children.Add(new TextBlock
            {
                Text = string.Join("\n", contents),
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
            });

            var saveRow = new Grid { ColumnSpacing = 8 };
            saveRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            saveRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nameBox = new TextBox
            {
                PlaceholderText = "Name this group to save (e.g. Daily Workspace)"
            };
            Grid.SetColumn(nameBox, 0);

            var saveBtn = new Button { Content = "Save this group" };
            saveBtn.Click += (_, _) =>
            {
                var saved = GroupPersistenceService.SaveGroup(g, nameBox.Text);
                if (saved == null)
                {
                    AppendLog($"Could not capture executable paths for group {g.Id}.");
                    return;
                }
                nameBox.Text = string.Empty;
                RenderSavedGroups();
                AppendLog($"Saved group '{saved.Name}' ({saved.Members.Count} app(s)).");
            };
            Grid.SetColumn(saveBtn, 1);

            saveRow.Children.Add(nameBox);
            saveRow.Children.Add(saveBtn);
            stack.Children.Add(saveRow);

            card.Child = stack;
            ActiveGroupsPanel.Children.Add(card);
        }
    }

    private void RefreshWindows()
    {
        var allWindows = _reparenting.EnumerateCandidateWindows();
        var settings = AppLock.Services.ServiceContainer.Settings.TabGroups;

        // Populate group-creation dropdowns with only currently eligible (non-blocked) windows.
        _candidates = allWindows
            .FindAll(win => TabGroupRulesEngine.CanGroupWindow(settings, win.ProcessName, win.ClassName, out _));
        FirstWindowCombo.Items.Clear();
        SecondWindowCombo.Items.Clear();

        foreach (var win in _candidates)
        {
            FirstWindowCombo.Items.Add(win.DisplayText);
            SecondWindowCombo.Items.Add(win.DisplayText);
        }

        if (_candidates.Count > 0) FirstWindowCombo.SelectedIndex = 0;
        if (_candidates.Count > 1) SecondWindowCombo.SelectedIndex = 1;

        // Populate block/allow list pickers with all running window process names (unfiltered).
        if (BlockAppPickerCombo != null && AllowAppPickerCombo != null)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var uniqueProcs = new List<string>();
            var displayLabels = new List<string>();
            foreach (var win in allWindows)
            {
                if (string.IsNullOrWhiteSpace(win.ProcessName) || !seen.Add(win.ProcessName)) continue;
                uniqueProcs.Add(win.ProcessName);
                string shortTitle = string.IsNullOrWhiteSpace(win.Title) ? string.Empty : win.Title;
                if (shortTitle.Length > 36) shortTitle = shortTitle[..33] + "...";
                displayLabels.Add(string.IsNullOrEmpty(shortTitle) ? win.ProcessName : $"{win.ProcessName} — {shortTitle}");
            }

            _pickerProcessNames = uniqueProcs;
            int prevBlock = BlockAppPickerCombo.SelectedIndex;
            int prevAllow = AllowAppPickerCombo.SelectedIndex;
            BlockAppPickerCombo.Items.Clear();
            AllowAppPickerCombo.Items.Clear();
            foreach (var label in displayLabels)
            {
                BlockAppPickerCombo.Items.Add(label);
                AllowAppPickerCombo.Items.Add(label);
            }
            if (prevBlock >= 0 && prevBlock < _pickerProcessNames.Count) BlockAppPickerCombo.SelectedIndex = prevBlock;
            if (prevAllow >= 0 && prevAllow < _pickerProcessNames.Count) AllowAppPickerCombo.SelectedIndex = prevAllow;
        }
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
        int restored = TabGroupManager.Shared.RestoreAllGroupsOnly();
        AppendLog($"Ungrouped all active groups: restored {restored} window(s).");
        RefreshUiState();
        RefreshWindows();
    }

    private void RestoreAllWindowsButton_Click(object sender, RoutedEventArgs e)
    {
        int restored = TabGroupManager.Shared.RestoreAllGroupsOnly();
        AppendLog($"Restored all grouped windows without disabling Tab Groups: {restored} window(s).");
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
