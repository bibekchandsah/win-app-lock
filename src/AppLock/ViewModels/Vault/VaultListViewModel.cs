using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using AppLock.Models.Vault;
using AppLock.Services;
using AppLock.Services.Vault;

namespace AppLock.ViewModels.Vault;

public sealed class UnregisteredVaultItem
{
    public Guid Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Path { get; init; } = string.Empty;
    public string ShortenedPath { get; init; } = string.Empty;
}

public partial class VaultListViewModel : ObservableObject
{
    private readonly List<VaultCardViewModel> _allVaults = new();
    private readonly List<UnregisteredVaultItem> _allUnregistered = new();

    [ObservableProperty]
    private ObservableCollection<VaultCardViewModel> _vaults = new();

    [ObservableProperty]
    private ObservableCollection<UnregisteredVaultItem> _unregisteredVaults = new();

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private bool _showRemovedVaults = false;

    [ObservableProperty]
    private bool _isEmpty = true;

    [ObservableProperty]
    private bool _hasVaults = false;

    [ObservableProperty]
    private bool _hasUnregisteredMatches = false;

    [ObservableProperty]
    private bool _showNoSearchResults = false;

    [ObservableProperty]
    private bool _hasNotConnectedVaults = false;

    [ObservableProperty]
    private bool _hasPendingRewrapVaults = false;

    [ObservableProperty]
    private bool _showBitLockerTip = false;

    [ObservableProperty]
    private string _bitLockerTipMessage = "Turn on BitLocker for extra protection on the drive holding your vaults.";

    partial void OnSearchQueryChanged(string value)
    {
        ApplyFilter();
    }

    partial void OnShowRemovedVaultsChanged(bool value)
    {
        ApplyFilter();
    }

    public VaultListViewModel()
    {
        LoadVaults();
    }

    public void LoadVaults()
    {
        _allVaults.Clear();
        _allUnregistered.Clear();
        var registered = ServiceContainer.Settings.Vault.Vaults;

        foreach (var reg in registered)
        {
            var card = new VaultCardViewModel(reg);
            if (!Directory.Exists(reg.Path))
            {
                card.Status = VaultStatus.NotConnected;
            }
            else if (ServiceContainer.VaultSessionManager.IsUnlocked(reg.Id))
            {
                card.IsUnlocked = true;
                card.Status = VaultStatus.Unlocked;
                var session = ServiceContainer.VaultSessionManager.GetSession(reg.Id);
                if (session != null)
                {
                    card.ItemCountDisplay = $"{session.Index.Items.Count} items";
                    card.SizeDisplay = "Open";
                }
            }
            else if (reg.PendingRewrap)
            {
                card.Status = VaultStatus.NeedsAttention;
            }
            _allVaults.Add(card);
        }

        ScanUnregisteredVaults(registered);
        ApplyFilter();
        CheckBitLockerStatus();
    }

    private void ScanUnregisteredVaults(List<VaultRegistration> registered)
    {
        try
        {
            var root = VaultFactory.GetDefaultVaultsRoot();
            if (!Directory.Exists(root)) return;

            foreach (var dir in Directory.GetDirectories(root))
            {
                try
                {
                    var cfgPath = Path.Combine(dir, VaultStorage.ConfigFileName);
                    var bakPath = Path.Combine(dir, VaultStorage.ConfigFileName + ".bak");
                    if (!File.Exists(cfgPath) && !File.Exists(bakPath)) continue;

                    var config = VaultStorage.LoadConfig(dir, fallbackToBak: true);
                    bool alreadyRegistered = registered.Any(v =>
                        v.Id == config.VaultId ||
                        string.Equals(v.Path, dir, StringComparison.OrdinalIgnoreCase));
                    if (alreadyRegistered) continue;

                    _allUnregistered.Add(new UnregisteredVaultItem
                    {
                        Id = config.VaultId,
                        Name = string.IsNullOrWhiteSpace(config.Name) ? Path.GetFileName(dir) : config.Name,
                        Path = dir,
                        ShortenedPath = ShortenPath(dir)
                    });
                }
                catch { }
            }
        }
        catch { }
    }

    private static string ShortenPath(string fullPath)
    {
        if (string.IsNullOrEmpty(fullPath)) return string.Empty;
        if (fullPath.Length <= 56) return fullPath;
        var root = Path.GetPathRoot(fullPath) ?? "";
        var leaf = Path.GetFileName(fullPath);
        return $"{root}…\\{leaf}";
    }

    private void ApplyFilter()
    {
        var query = (SearchQuery ?? string.Empty).Trim();
        bool isSearching = !string.IsNullOrEmpty(query);

        Vaults.Clear();
        var filteredRegistered = isSearching
            ? _allVaults.Where(v =>
                v.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                v.Path.Contains(query, StringComparison.OrdinalIgnoreCase))
            : _allVaults;

        foreach (var card in filteredRegistered)
            Vaults.Add(card);

        UnregisteredVaults.Clear();
        if (isSearching || ShowRemovedVaults)
        {
            var filteredUnreg = isSearching
                ? _allUnregistered.Where(v =>
                    v.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    v.Path.Contains(query, StringComparison.OrdinalIgnoreCase))
                : _allUnregistered;
            foreach (var item in filteredUnreg)
                UnregisteredVaults.Add(item);
        }

        HasVaults = Vaults.Count > 0;
        HasUnregisteredMatches = UnregisteredVaults.Count > 0;
        IsEmpty = !isSearching && !ShowRemovedVaults && _allVaults.Count == 0;
        ShowNoSearchResults = isSearching && Vaults.Count == 0 && UnregisteredVaults.Count == 0;
        HasNotConnectedVaults = _allVaults.Any(v => v.Status == VaultStatus.NotConnected);
        HasPendingRewrapVaults = _allVaults.Any(v => v.PendingRewrap);
    }

    private void CheckBitLockerStatus()
    {
        try
        {
            if (_allVaults.Count > 0)
            {
                var firstPath = _allVaults.FirstOrDefault(v => !string.IsNullOrEmpty(v.Path))?.Path;
                if (!string.IsNullOrEmpty(firstPath))
                {
                    var drive = Path.GetPathRoot(firstPath);
                    if (!string.IsNullOrEmpty(drive))
                    {
                        BitLockerTipMessage = $"Turn on BitLocker on drive {drive} for extra protection.";
                    }
                }
            }
            // By default false, user can enable tip or if detected
            ShowBitLockerTip = false;
        }
        catch
        {
            ShowBitLockerTip = false;
        }
    }
}
