using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using AppLock.Models;
using AppLock.Services;
using AppLock.Services.Firewall;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
#if !APPLOCK_TESTS
using Microsoft.UI.Dispatching;
#endif

namespace AppLock.ViewModels;

public enum ListeningPortSortOrder
{
    Port,
    App,
    Scope,
    Pid
}

#if APPLOCK_TESTS
public class DispatcherQueue
{
    public bool TryEnqueue(Action a) { a(); return true; }
}
#endif

public partial class ListeningPortsViewModel : ObservableObject, IDisposable
{
    private readonly IListeningPortService _portService;
    private readonly DispatcherQueue? _dispatcherQueue;
    private readonly List<ListeningPortItemViewModel> _allPorts = new();
    private System.Threading.Timer? _autoRefreshTimer;
    private bool _isFirstSnapshot = true;
    private bool _disposed;
    private bool _isLoadingSettings;

    public Func<AppSettings?>? SettingsProvider { get; set; }
    public Action<AppSettings>? SettingsSaver { get; set; }

    public ObservableCollection<ListeningPortItemViewModel> Ports { get; } = new();
    public ObservableCollection<ListeningPortGroupViewModel> GroupedPorts { get; } = new();

    [ObservableProperty] private int _totalListeningCount;
    [ObservableProperty] private int _reachableCount;
    [ObservableProperty] private int _localhostCount;
    [ObservableProperty] private int _blockedCount;
    [ObservableProperty] private string _lastUpdatedText = "Never";
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private string _selectedFilter = "All"; // All, Reachable, Localhost, Blocked, TCP, UDP, IPv4, IPv6
    [ObservableProperty] private bool _groupByApp = true;
    [ObservableProperty] private bool _showSystemServices = true;
    [ObservableProperty] private bool _hideUdp = false;
    [ObservableProperty] private bool _watchNewPorts = false;
    [ObservableProperty] private string _toastAnchor = "BottomRight";
    [ObservableProperty] private string _toastTheme = "FollowSystem";
    [ObservableProperty] private bool _toastSound = true;
    [ObservableProperty] private int _knownPortsCount;
    [ObservableProperty] private ListeningPortSortOrder _sortBy = ListeningPortSortOrder.Port;
    [ObservableProperty] private bool _hasItems;

    public event Action? VisibilityOrFilterUpdated;

    public ListeningPortsViewModel(IListeningPortService portService, DispatcherQueue? dispatcherQueue = null)
    {
        _portService = portService;
        _dispatcherQueue = dispatcherQueue;
    }

    public void LoadSettings()
    {
        _isLoadingSettings = true;
        try
        {
            var s = SettingsProvider?.Invoke()?.ListeningPorts;
            if (s != null)
            {
                GroupByApp = s.GroupByApp;
                ShowSystemServices = s.ShowSystemServices;
                HideUdp = s.HideUdp;
                WatchNewPorts = s.WatchNewPorts;
                ToastAnchor = s.ToastAnchor ?? "BottomRight";
                ToastTheme = s.ToastTheme ?? "FollowSystem";
                ToastSound = s.ToastSound;
                KnownPortsCount = s.KnownPorts?.Count ?? 0;
            }
        }
        finally
        {
            _isLoadingSettings = false;
        }
    }

    private void SaveSettings()
    {
        if (_isLoadingSettings) return;
        var s = SettingsProvider?.Invoke();
        if (s != null)
        {
            s.ListeningPorts.GroupByApp = GroupByApp;
            s.ListeningPorts.ShowSystemServices = ShowSystemServices;
            s.ListeningPorts.HideUdp = HideUdp;
            s.ListeningPorts.WatchNewPorts = WatchNewPorts;
            s.ListeningPorts.ToastAnchor = ToastAnchor;
            s.ListeningPorts.ToastTheme = ToastTheme;
            s.ListeningPorts.ToastSound = ToastSound;
            SettingsSaver?.Invoke(s);
        }
    }

    partial void OnToastAnchorChanged(string value) => SaveSettings();
    partial void OnToastThemeChanged(string value) => SaveSettings();
    partial void OnToastSoundChanged(bool value) => SaveSettings();

    partial void OnWatchNewPortsChanged(bool value)
    {
        if (_isLoadingSettings) return;
        SaveSettings();
#if !APPLOCK_TESTS
        try
        {
            if (value)
            {
                ServiceContainer.PortWatchService.Start();
            }
            else
            {
                ServiceContainer.PortWatchService.Stop();
            }
        }
        catch { }
#endif
    }

    private void RunOnDispatcher(Action action)
    {
        if (_dispatcherQueue != null)
        {
            _dispatcherQueue.TryEnqueue(() => action());
        }
        else
        {
            action();
        }
    }

    public async Task LoadPortsAsync(bool isManualOrInitial = false, CancellationToken ct = default)
    {
        if (isManualOrInitial || _allPorts.Count == 0)
        {
            IsLoading = true;
        }

        try
        {
            var rawList = await _portService.GetListeningPortsAsync(ct);

            RunOnDispatcher(() =>
            {
                ApplySnapshot(rawList);
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ListeningPortsViewModel] LoadPortsAsync failed: {ex.Message}");
        }
        finally
        {
            if (isManualOrInitial || IsLoading)
            {
                RunOnDispatcher(() => IsLoading = false);
            }
        }
    }

    /// <summary>
    /// In-place diff update — preserves scroll position, expand/collapse state, and eliminates UI flicker.
    /// Distinguishes brand new ports with a "New" badge for 60 seconds.
    /// </summary>
    public void ApplySnapshot(IReadOnlyList<ListeningPort> rawList)
    {
        var freshByKey = rawList
            .GroupBy(p => $"{p.Protocol}:{p.LocalAddress}:{p.Port}:{p.Pid}")
            .ToDictionary(g => g.Key, g => g.First());

        var seenKeys = new HashSet<string>();

        // 1. In-place update existing items or remove disappeared ones
        for (int i = _allPorts.Count - 1; i >= 0; i--)
        {
            var existing = _allPorts[i];
            if (freshByKey.TryGetValue(existing.Key, out var fresh))
            {
                seenKeys.Add(existing.Key);
                existing.UpdateFrom(fresh);
                existing.RefreshIsNew();
            }
            else
            {
                _allPorts.RemoveAt(i);
            }
        }

        // 2. Append new items
        bool markAsNew = !_isFirstSnapshot;
        foreach (var p in rawList.OrderBy(p => p.Port).ThenBy(p => p.Protocol))
        {
            var key = $"{p.Protocol}:{p.LocalAddress}:{p.Port}:{p.Pid}";
            if (!seenKeys.Contains(key))
            {
                seenKeys.Add(key);
                _allPorts.Add(new ListeningPortItemViewModel(p, isNewlyDiscovered: markAsNew));
            }
        }

        _isFirstSnapshot = false;

        TotalListeningCount = _allPorts.Count;
        ReachableCount = _allPorts.Count(p => p.IsReachable);
        LocalhostCount = _allPorts.Count(p => p.Scope == PortScope.LocalhostOnly);
        BlockedCount = CountBlockedPorts();
        LastUpdatedText = DateTime.Now.ToString("HH:mm:ss");

        ApplyFilter();
    }

    /// <summary>
    /// Number of ports AppLock blocks: live ports that report an AppLock block plus every stored
    /// block rule, so a rule whose process is not listening right now still counts.
    /// </summary>
    private int CountBlockedPorts()
    {
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var port in _allPorts.Where(p => p.Exposure == FirewallExposure.BlockedByAppLock))
        {
            keys.Add($"{port.Protocol}:{port.Port}");
        }

        foreach (var rule in ReadPortRules())
        {
            if (TryGetRulePort(rule, out var protocol, out var port))
            {
                keys.Add($"{protocol}:{port}");
            }
        }

        return keys.Count;
    }

    private List<PortRuleEntry> ReadPortRules()
        => SettingsProvider?.Invoke()?.ListeningPorts?.PortRules ?? new List<PortRuleEntry>();

    /// <summary>Reads a stored rule's protocol and port; ranges ("8000-8100") are skipped.</summary>
    private static bool TryGetRulePort(PortRuleEntry rule, out string protocol, out int port)
    {
        protocol = (rule.Protocol ?? "TCP").Trim().ToUpperInvariant();
        port = 0;

        var raw = rule.LocalPorts?.Trim();
        return !string.IsNullOrEmpty(raw) &&
               int.TryParse(raw, out port) &&
               port > 0 && port <= 65535;
    }

    /// <summary>
    /// Rows for block rules that have no live blocked port to represent them. Blocked is a firewall
    /// state, not a listening state: the process may have closed its socket since the rule was
    /// created, and the list looked empty (or held only what had just been blocked) without these.
    /// </summary>
    private List<ListeningPortItemViewModel> BuildBlockedRuleItems()
    {
        var items = new List<ListeningPortItemViewModel>();

        foreach (var rule in ReadPortRules())
        {
            if (!TryGetRulePort(rule, out var protocol, out var rulePort))
                continue;

            // A live port that already reports the block is listed from the snapshot instead.
            if (_allPorts.Any(p => p.Port == rulePort &&
                                   string.Equals(p.Protocol, protocol, StringComparison.OrdinalIgnoreCase) &&
                                   p.IsBlocked))
            {
                continue;
            }

            items.Add(new ListeningPortItemViewModel(new ListeningPort(
                protocol,
                IPAddress.Any,
                rulePort,
                0,
                null,
                "Firewall block rule",
                null,
                Array.Empty<string>(),
                PortScope.AllInterfaces,
                FirewallExposure.BlockedByAppLock,
                null,
                null,
                MatchingRuleName: $"AppLock - Block port {rulePort}/{protocol}",
                ActiveProfileName: "All Profiles")));
        }

        return items;
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        await LoadPortsAsync(isManualOrInitial: true);
    }

    partial void OnSearchQueryChanged(string value) => ApplyFilter();
    partial void OnSelectedFilterChanged(string value) => ApplyFilter();

    partial void OnGroupByAppChanged(bool value)
    {
        SaveSettings();
        VisibilityOrFilterUpdated?.Invoke();
    }

    partial void OnShowSystemServicesChanged(bool value)
    {
        SaveSettings();
        ApplyFilter();
    }

    partial void OnHideUdpChanged(bool value)
    {
        SaveSettings();
        ApplyFilter();
    }

    partial void OnSortByChanged(ListeningPortSortOrder value) => ApplyFilter();

    public void ApplyFilter()
    {
        var q = SearchQuery?.Trim() ?? string.Empty;
        var filter = SelectedFilter;

        var filtered = _allPorts.AsEnumerable();

        // 1. Filter Chip
        if (filter.Equals("Reachable", StringComparison.OrdinalIgnoreCase))
        {
            filtered = filtered.Where(p => p.IsReachable);
        }
        else if (filter.Equals("Localhost", StringComparison.OrdinalIgnoreCase))
        {
            filtered = filtered.Where(p => p.Scope == PortScope.LocalhostOnly);
        }
        else if (filter.Equals("Blocked", StringComparison.OrdinalIgnoreCase))
        {
            filtered = filtered
                .Where(p => p.IsBlocked)
                .Concat(BuildBlockedRuleItems());
        }
        else if (filter.Equals("TCP", StringComparison.OrdinalIgnoreCase))
        {
            filtered = filtered.Where(p => p.Protocol.Equals("TCP", StringComparison.OrdinalIgnoreCase));
        }
        else if (filter.Equals("UDP", StringComparison.OrdinalIgnoreCase))
        {
            filtered = filtered.Where(p => p.Protocol.Equals("UDP", StringComparison.OrdinalIgnoreCase));
        }
        else if (filter.Equals("IPv4", StringComparison.OrdinalIgnoreCase))
        {
            filtered = filtered.Where(p => p.IsIPv4);
        }
        else if (filter.Equals("IPv6", StringComparison.OrdinalIgnoreCase))
        {
            filtered = filtered.Where(p => p.IsIPv6);
        }

        // 2. Options / Toggles
        if (HideUdp)
        {
            filtered = filtered.Where(p => !p.Protocol.Equals("UDP", StringComparison.OrdinalIgnoreCase));
        }

        if (!ShowSystemServices)
        {
            filtered = filtered.Where(p => !p.IsSystemOrService);
        }

        // 3. Search Query
        if (!string.IsNullOrEmpty(q))
        {
            filtered = filtered.Where(p =>
                p.Port.ToString().Contains(q) ||
                p.Protocol.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                p.AddressAndPort.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                p.AppName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                p.Pid.ToString().Contains(q) ||
                (p.ServiceName != null && p.ServiceName.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                (p.ServiceLabel != null && p.ServiceLabel.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                (p.Publisher != null && p.Publisher.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                (p.HintText != null && p.HintText.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                (p.AppPath != null && p.AppPath.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                p.ScopeText.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        // 4. Stable Sorting
        IOrderedEnumerable<ListeningPortItemViewModel> sorted = SortBy switch
        {
            ListeningPortSortOrder.App => filtered.OrderBy(p => p.DisplayAppName, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Port),
            ListeningPortSortOrder.Scope => filtered.OrderByDescending(p => (int)p.Scope).ThenBy(p => p.Port),
            ListeningPortSortOrder.Pid => filtered.OrderBy(p => p.Pid).ThenBy(p => p.Port),
            _ => filtered.OrderBy(p => p.Port).ThenBy(p => p.Protocol)
        };

        var targetList = sorted.ToList();
        HasItems = targetList.Count > 0;

        // 5. In-place diff update for flat Ports list
        for (int i = Ports.Count - 1; i >= 0; i--)
        {
            var existing = Ports[i];
            if (!targetList.Any(t => t.Key == existing.Key))
            {
                Ports.RemoveAt(i);
            }
        }

        for (int i = 0; i < targetList.Count; i++)
        {
            var targetItem = targetList[i];
            int existingIndex = -1;
            for (int j = 0; j < Ports.Count; j++)
            {
                if (Ports[j].Key == targetItem.Key)
                {
                    existingIndex = j;
                    break;
                }
            }

            if (existingIndex >= 0)
            {
                if (existingIndex != i)
                {
                    Ports.Move(existingIndex, i);
                }
            }
            else
            {
                if (i < Ports.Count)
                    Ports.Insert(i, targetItem);
                else
                    Ports.Add(targetItem);
            }
        }

        // 6. In-place diff update for GroupedPorts
        string GetGroupKey(ListeningPortItemViewModel p)
        {
            if (!string.IsNullOrEmpty(p.AppPath))
                return p.AppPath.ToLowerInvariant();
            if (!string.IsNullOrEmpty(p.AppName))
                return p.AppName.ToLowerInvariant();
            return $"pid:{p.Pid}";
        }

        var groups = targetList.GroupBy(GetGroupKey).ToList();

        IEnumerable<IGrouping<string, ListeningPortItemViewModel>> orderedGroups = SortBy switch
        {
            ListeningPortSortOrder.App => groups.OrderBy(g => g.First().DisplayAppName, StringComparer.OrdinalIgnoreCase),
            ListeningPortSortOrder.Scope => groups.OrderByDescending(g => g.Max(p => (int)p.Scope)).ThenBy(g => g.Min(p => p.Port)),
            ListeningPortSortOrder.Pid => groups.OrderBy(g => g.First().Pid),
            _ => groups.OrderBy(g => g.Min(p => p.Port)).ThenBy(g => g.First().AppName)
        };
        var orderedGroupList = orderedGroups.ToList();

        for (int i = GroupedPorts.Count - 1; i >= 0; i--)
        {
            var existing = GroupedPorts[i];
            if (!orderedGroupList.Any(g => g.Key == existing.Key))
            {
                GroupedPorts.RemoveAt(i);
            }
        }

        for (int i = 0; i < orderedGroupList.Count; i++)
        {
            var groupData = orderedGroupList[i];
            var existingGroup = GroupedPorts.FirstOrDefault(g => g.Key == groupData.Key);
            if (existingGroup != null)
            {
                existingGroup.UpdateGroup(groupData);
                int curIdx = GroupedPorts.IndexOf(existingGroup);
                if (curIdx != i)
                {
                    GroupedPorts.Move(curIdx, i);
                }
            }
            else
            {
                var newGroup = new ListeningPortGroupViewModel(groupData.Key);
                newGroup.UpdateGroup(groupData);
                if (i < GroupedPorts.Count)
                    GroupedPorts.Insert(i, newGroup);
                else
                    GroupedPorts.Add(newGroup);
            }
        }

        VisibilityOrFilterUpdated?.Invoke();
    }

    public void StartAutoRefresh(int intervalSeconds = 5)
    {
        StopAutoRefresh();
        _autoRefreshTimer = new System.Threading.Timer(_ =>
        {
            RunOnDispatcher(() =>
            {
                _ = LoadPortsAsync(isManualOrInitial: false);
            });
        }, null, TimeSpan.Zero, TimeSpan.FromSeconds(intervalSeconds));
    }

    public void StopAutoRefresh()
    {
        _autoRefreshTimer?.Dispose();
        _autoRefreshTimer = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopAutoRefresh();
    }

    public async Task<(bool Success, string? Error)> BlockPortAsync(ListeningPortItemViewModel portItem, IFirewallService firewall)
    {
        var settings = SettingsProvider?.Invoke();
        if (settings == null) return (false, "Settings not available");

        string protoUpper = portItem.Protocol.ToUpperInvariant();
        var portRule = new PortRuleEntry
        {
            Id = Guid.NewGuid(),
            Protocol = protoUpper,
            LocalPorts = portItem.Port.ToString(),
            Profiles = int.MaxValue,
            Created = DateTime.UtcNow,
            Note = $"Blocked via Listening Ports ({portItem.DisplayAppName})"
        };

        bool created = await firewall.CreatePortBlockRuleAsync(protoUpper, portItem.Port, portRule.Id, portRule.Profiles, portRule.Note);
        if (!created) return (false, "Failed to create firewall rule. Ensure AppLock is running as administrator.");

        settings.ListeningPorts.PortRules.RemoveAll(r =>
            string.Equals(r.Protocol, protoUpper, StringComparison.OrdinalIgnoreCase) &&
            r.LocalPorts == portRule.LocalPorts);
        settings.ListeningPorts.PortRules.Add(portRule);
        SettingsSaver?.Invoke(settings);

        FirewallExposureEvaluator.InvalidateCache();
        ListeningPortService.InvalidateCache();

        portItem.UpdateExposure(
            FirewallExposure.BlockedByAppLock,
            $"AppLock - Block port {portItem.Port}/{protoUpper}",
            "All Profiles");

        _ = LoadPortsAsync(isManualOrInitial: false);
        return (true, null);
    }

    public async Task<(bool Success, string? Error)> UnblockPortAsync(ListeningPortItemViewModel portItem, IFirewallService firewall)
    {
        var settings = SettingsProvider?.Invoke();
        if (settings == null) return (false, "Settings not available");

        string protoUpper = portItem.Protocol.ToUpperInvariant();
        bool removed = await firewall.RemovePortBlockRuleAsync(protoUpper, portItem.Port);

        int removedCount = settings.ListeningPorts.PortRules.RemoveAll(r =>
            string.Equals(r.Protocol, protoUpper, StringComparison.OrdinalIgnoreCase) &&
            (r.LocalPorts == portItem.Port.ToString() || r.LocalPorts == "*"));

        // If this port was also or instead blocked by an inbound app rule, unblock it too
        if (!string.IsNullOrEmpty(portItem.AppPath))
        {
            var appRule = settings.NetworkRules.FirstOrDefault(r =>
                string.Equals(r.ExePath, portItem.AppPath, StringComparison.OrdinalIgnoreCase));
            if (appRule != null && appRule.BlockInbound)
            {
                appRule.BlockInbound = false;
                if (!appRule.BlockOutbound)
                {
                    appRule.Blocked = false;
                }
                string ruleName = appRule.CustomRuleName ?? $"AppLock - {appRule.DisplayName}";
                await firewall.RemoveRuleAsync($"{ruleName} (Inbound)");
            }
        }

        SettingsSaver?.Invoke(settings);

        FirewallExposureEvaluator.InvalidateCache();
        ListeningPortService.InvalidateCache();

        portItem.UpdateExposure(
            portItem.Scope == PortScope.LocalhostOnly ? FirewallExposure.LocalhostUnfiltered : FirewallExposure.AllowedByRule,
            null,
            "All Profiles");

        _ = LoadPortsAsync(isManualOrInitial: false);
        return (true, null);
    }

    public async Task<(bool Success, string? Error)> BlockAppInboundAsync(ListeningPortItemViewModel portItem, IFirewallService firewall)
    {
        if (string.IsNullOrEmpty(portItem.AppPath))
            return (false, "Cannot block an app without an executable path.");

        var settings = SettingsProvider?.Invoke();
        if (settings == null) return (false, "Settings not available");

        var existing = settings.NetworkRules.FirstOrDefault(r =>
            string.Equals(r.ExePath, portItem.AppPath, StringComparison.OrdinalIgnoreCase));

        if (existing != null)
        {
            existing.BlockInbound = true;
            existing.Blocked = true;
        }
        else
        {
            existing = new NetworkRuleEntry
            {
                Id = Guid.NewGuid(),
                DisplayName = portItem.AppName,
                ExePath = portItem.AppPath,
                BlockInbound = true,
                BlockOutbound = false,
                Blocked = true,
                Profiles = 0x7
            };
            settings.NetworkRules.Add(existing);
        }

        string ruleName = existing.CustomRuleName ?? $"AppLock - {existing.DisplayName}";
        bool success = await firewall.CreateRuleAsync(
            ruleName,
            existing.ExePath,
            blockInbound: true,
            blockOutbound: existing.BlockOutbound,
            profiles: existing.Profiles,
            id: existing.Id);

        if (success)
        {
            SettingsSaver?.Invoke(settings);
            FirewallExposureEvaluator.InvalidateCache();
            ListeningPortService.InvalidateCache();

            portItem.UpdateExposure(
                FirewallExposure.BlockedByAppLock,
                $"{ruleName} (Inbound)",
                "All Profiles");

            _ = LoadPortsAsync(isManualOrInitial: false);
            return (true, null);
        }
        return (false, "Failed to create inbound rule for this app in Windows Firewall.");
    }

    public async Task<(bool Success, string? Error)> UnblockAppInboundAsync(ListeningPortItemViewModel portItem, IFirewallService firewall)
    {
        if (string.IsNullOrEmpty(portItem.AppPath)) return (false, "No executable path.");

        var settings = SettingsProvider?.Invoke();
        if (settings == null) return (false, "Settings not available");

        var existing = settings.NetworkRules.FirstOrDefault(r =>
            string.Equals(r.ExePath, portItem.AppPath, StringComparison.OrdinalIgnoreCase));

        if (existing != null)
        {
            existing.BlockInbound = false;
            if (!existing.BlockOutbound)
            {
                existing.Blocked = false;
            }
            string ruleName = existing.CustomRuleName ?? $"AppLock - {existing.DisplayName}";
            await firewall.RemoveRuleAsync($"{ruleName} (Inbound)");
            SettingsSaver?.Invoke(settings);

            FirewallExposureEvaluator.InvalidateCache();
            ListeningPortService.InvalidateCache();

            portItem.UpdateExposure(
                portItem.Scope == PortScope.LocalhostOnly ? FirewallExposure.LocalhostUnfiltered : FirewallExposure.AllowedByRule,
                null,
                "All Profiles");

            _ = LoadPortsAsync(isManualOrInitial: false);
            return (true, null);
        }
        return (true, null);
    }

    public async Task<int> CheckAndRepairDriftedPortRulesAsync(IFirewallService firewall)
    {
        var settings = SettingsProvider?.Invoke();
        if (settings?.ListeningPorts?.PortRules == null || settings.ListeningPorts.PortRules.Count == 0)
            return 0;

        var syncService = new RuleSyncService(firewall);
        var drifted = await syncService.DetectPortRuleDriftAsync(settings.ListeningPorts.PortRules);
        if (drifted.Count > 0)
        {
            var result = await syncService.RepairPortRulesAsync(drifted);
            _ = LoadPortsAsync(isManualOrInitial: false);
            return result.Repaired;
        }
        return 0;
    }
}
