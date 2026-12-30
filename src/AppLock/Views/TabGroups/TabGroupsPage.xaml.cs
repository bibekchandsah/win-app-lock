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
        RefreshWindows();
        RefreshUiState();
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
        if (_syncingSettings) return;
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
            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var label = new TextBlock
            {
                Text = $"Group {g.Id} — {g.TabCount} tab(s) ({g.Placement})",
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 13
            };
            Grid.SetColumn(label, 0);

            var ungroupBtn = new Button { Content = "Ungroup" };
            ungroupBtn.Click += (_, _) =>
            {
                g.Dispose();
                AppendLog($"Ungrouped group {g.Id} and restored its windows.");
                RefreshWindows();
            };
            Grid.SetColumn(ungroupBtn, 1);

            grid.Children.Add(label);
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
        if (_syncingToggle) return;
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
