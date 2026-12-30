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
    private SpikeHostWindow? _activeHost;

    public TabGroupsPage()
    {
        this.InitializeComponent();
        this.Loaded += TabGroupsPage_Loaded;
        this.Unloaded += TabGroupsPage_Unloaded;
    }

    private void TabGroupsPage_Loaded(object sender, RoutedEventArgs e)
    {
        PanicRestoreService.Shared.StateChanged -= OnPanicStateChanged;
        PanicRestoreService.Shared.StateChanged += OnPanicStateChanged;

        string integrity = WindowReparentingService.GetProcessIntegrityLabel(Environment.ProcessId, out _);
        ProcessIntegrityText.Text = $"AppLock integrity level: {integrity}";
        RefreshWindows();
        UpdatePanicStatus();
    }

    private void TabGroupsPage_Unloaded(object sender, RoutedEventArgs e)
    {
        PanicRestoreService.Shared.StateChanged -= OnPanicStateChanged;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        RefreshWindows();
        UpdatePanicStatus();
    }

    private void OnPanicStateChanged(object? sender, EventArgs e)
    {
        DispatcherQueue?.TryEnqueue(UpdatePanicStatus);
    }

    private void UpdatePanicStatus()
    {
        int count = PanicRestoreService.Shared.TrackedCount;
        PanicStatusText.Text = count == 0
            ? "No windows are currently reparented by AppLock."
            : $"{count} window(s) currently reparented in active spike host(s). Click restore to undo immediately.";
        UngroupSpikeButton.IsEnabled = _activeHost != null && _activeHost.Handle != IntPtr.Zero;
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
        SpikeLogBox.Text = _log.ToString();
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        if (Frame.CanGoBack) Frame.GoBack();
        else Frame.Navigate(typeof(OthersPage));
    }

    private void RefreshWindowsButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshWindows();
        AppendLog($"Refreshed window list: {_candidates.Count} candidate top-level window(s).");
    }

    private void GroupTwoButton_Click(object sender, RoutedEventArgs e)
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

        var w1 = _candidates[i1];
        var w2 = _candidates[i2];
        var placement = PlacementCombo.SelectedIndex == 1 ? TabPlacement.Integrated : TabPlacement.Above;

        _activeHost?.Dispose();
        _activeHost = new SpikeHostWindow(placement);
        _activeHost.HostClosed += (_, _) => DispatcherQueue?.TryEnqueue(() =>
        {
            _activeHost = null;
            UpdatePanicStatus();
        });

        AppendLog($"Created spike host 0x{_activeHost.Handle.ToInt64():X} ({placement}).");

        var r1 = _activeHost.AddWindow(w1.Handle);
        AppendLog($"Window 1 ({w1.ProcessName}): {r1.Message}");

        var r2 = _activeHost.AddWindow(w2.Handle);
        AppendLog($"Window 2 ({w2.ProcessName}): {r2.Message}");

        if (!r1.Succeeded && !r2.Succeeded)
        {
            AppendLog("Neither window could be reparented. Closing empty spike host.");
            _activeHost.Dispose();
            _activeHost = null;
        }

        UpdatePanicStatus();
    }

    private void UngroupSpikeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeHost != null)
        {
            _activeHost.Dispose();
            _activeHost = null;
            AppendLog("Ungrouped active spike host and restored windows.");
        }
        UpdatePanicStatus();
    }

    private void PanicRestoreButton_Click(object sender, RoutedEventArgs e)
    {
        int restored = PanicRestoreService.Shared.RestoreAllWindows();
        _activeHost = null;
        AppendLog($"PANIC RESTORE executed: restored {restored} tracked window(s) and cleared crash manifest.");
        UpdatePanicStatus();
        RefreshWindows();
    }
}
