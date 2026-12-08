using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AppLock.Models;
using AppLock.Views;
using Microsoft.UI.Dispatching;

namespace AppLock.Services.SpeedMeter;

/// <summary>
/// Owns the speed meter lifecycle: the sampling timer, the stats provider and the widget window.
/// Counters are read on a background thread; only the UI update is marshalled back.
/// </summary>
public sealed class SpeedMeterService : IDisposable
{
    private readonly DispatcherQueue _dispatcher;
    private readonly NetworkStatsProvider _provider = new();
    private readonly SystemStatsProvider _systemStats = new();
    private readonly ConnectivityMonitor _connectivity;
    private readonly ConnectionToastService _toasts;
    private readonly UsageStore _usage = new();
    private readonly TopAppsProvider _topApps = new();
    private readonly HashSet<string> _warningsFired = new();
    private string _warnSignature = string.Empty;

    private bool _metered;
    private bool _vpn;
    private int _meterTick;
    private int _topTick;
    private TopAppsStats _lastTopApps = TopAppsStats.Empty;
    private readonly PerAppNetworkProvider _perAppNetwork = new();
    private int? _lastBatteryPercent;
    private bool? _lastBatteryOnAc;

    private DateTime? _idleSince;
    private bool _idleHidden;

    private DispatcherQueueTimer? _timer;
    private SpeedWidgetWindow? _widget;
    private NetworkFlyoutWindow? _flyout;
    private QualityMonitor? _quality;
    private int _sampling;

    private long _sessionDown;
    private long _sessionUp;

    public SpeedMeterService(DispatcherQueue dispatcherQueue)
    {
        _dispatcher = dispatcherQueue;
        _connectivity = new ConnectivityMonitor(dispatcherQueue);
        _toasts = new ConnectionToastService(dispatcherQueue);
    }

    /// <summary>Connection alerts, also used by the page's preview buttons.</summary>
    public ConnectionToastService ToastService => _toasts;

    /// <summary>Outage history for the details flyout.</summary>
    public ConnectivityMonitor Connectivity => _connectivity;

    /// <summary>Local data usage history (page, flyout and cap warnings).</summary>
    public UsageStore Usage => _usage;

    public bool IsRunning { get; private set; }

    /// <summary>Paused from the details flyout; sampling and pings stop until resumed.</summary>
    public bool IsPaused { get; private set; }

    private int _hotkeyId = -1;

    /// <summary>Raised on the UI thread once per sample.</summary>
    public event EventHandler<NetworkSpeedSample>? SampleUpdated;

    /// <summary>Raised on the UI thread once per sample with the optional CPU/RAM rows.</summary>
    public event EventHandler<SystemStats>? StatsUpdated;

    public void Start()
    {
        if (IsRunning) return;
        IsRunning = true;

        ApplySettings();
        EnsureWidget();

        var interval = Math.Clamp(ServiceContainer.Settings.SpeedMeter.IntervalSeconds, 0.5, 2.0);

        _timer = _dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(interval);
        _timer.IsRepeating = true;
        _timer.Tick += (_, _) => SampleOnce();
        _timer.Start();

        RegisterHotkey();
        _connectivity.ApplySettings();
        _connectivity.ConnectionChanged -= OnConnectionChanged;
        _connectivity.ConnectionChanged += OnConnectionChanged;
        _connectivity.Start();

        SampleOnce();
    }

    public void Stop()
    {
        if (!IsRunning) return;
        IsRunning = false;

        _timer?.Stop();
        _timer = null;

        _connectivity.ConnectionChanged -= OnConnectionChanged;
        _connectivity.Stop();
        CloseFlyout();
        _usage.FlushIfDue(DateTime.Now, force: true);

        // Let an in-flight sample finish: the system-stats path queries WMI, and terminating the
        // process inside a WMI/COM call is what leaves Windows showing the "overrun of a stack-based
        // buffer" dialog when AppLock closes.
        for (var wait = 0; wait < 40 && Volatile.Read(ref _sampling) == 1; wait++)
        {
            Thread.Sleep(50);
        }

        _toasts.CloseAll();

        try
        {
            _widget?.Close();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SpeedMeter] Widget close error: {ex.Message}");
        }
        _widget = null;
    }

    /// <summary>Re-reads appearance/behavior settings without restarting the timer.</summary>
    public void ApplySettings()
    {
        var settings = ServiceContainer.Settings.SpeedMeter;

        _provider.AdapterMode = settings.AdapterMode;
        _provider.AdapterId = settings.AdapterId;
        _provider.IncludeVirtualAdapters = settings.IncludeVirtualAdapters;

        // Only the metrics that are shown or warned about are read, so the rest cost nothing.
        var warn = settings.WarnNotifications;

        _systemStats.TrackCpu = settings.ShowCpu || (warn && settings.WarnCpuPercent > 0);
        _systemStats.TrackRam = settings.ShowRam || (warn && settings.WarnRamPercent > 0);
        _systemStats.TrackDisk = settings.ShowDisk || (warn && settings.WarnDiskPercent > 0);
        _systemStats.TrackGpu = settings.ShowGpu || settings.ShowTopApps || (warn && settings.WarnGpuPercent > 0);
        _systemStats.TrackBattery = settings.ShowBattery || settings.BatteryAlerts;

        // Re-arm the warnings when the thresholds or the toggle change. A metric that was already
        // announced at the old limit stayed quiet until it dropped below 90% of the new one — which
        // for a low limit like 5% almost never happens — so lowering a threshold looked like the
        // warning had stopped working.
        var warnSignature = $"{settings.WarnNotifications}|{settings.WarnCpuPercent}|{settings.WarnRamPercent}|" +
                            $"{settings.WarnDiskPercent}|{settings.WarnGpuPercent}|{settings.WarnDownMbps}|{settings.WarnUpMbps}";
        if (!string.Equals(warnSignature, _warnSignature, StringComparison.Ordinal))
        {
            _warnSignature = warnSignature;
            _warningsFired.Clear();
        }

        _connectivity.ApplySettings();

        if (_timer is not null)
        {
            _timer.Interval = TimeSpan.FromSeconds(Math.Clamp(settings.IntervalSeconds, 0.5, 2.0));
        }

        _widget?.ApplySettings();
    }

    /// <summary>Temporarily previews an appearance preset on the floating widget without persisting it.</summary>
    public void PreviewAppearance(SpeedMeterSettings settings)
    {
        var warn = settings.WarnNotifications;
        _systemStats.TrackCpu = settings.ShowCpu || (warn && settings.WarnCpuPercent > 0);
        _systemStats.TrackRam = settings.ShowRam || (warn && settings.WarnRamPercent > 0);
        _systemStats.TrackDisk = settings.ShowDisk || (warn && settings.WarnDiskPercent > 0);
        _systemStats.TrackGpu = settings.ShowGpu || settings.ShowTopApps || (warn && settings.WarnGpuPercent > 0);
        _systemStats.TrackBattery = settings.ShowBattery || settings.BatteryAlerts;

        _widget?.PreviewAppearance(settings);
    }

    /// <summary>Shows the widget again if it was closed while the service kept running.</summary>
    public void ShowWidget()
    {
        if (!IsRunning) return;
        EnsureWidget();
        RevealWidget();
    }

    /// <summary>Brings the widget back when it is hidden by idle or a dropped connection.</summary>
    public void RevealWidget()
    {
        _idleSince = null;
        _idleHidden = false;
        _widget?.SetIdleHidden(false);
        _widget?.SetDisconnectedHidden(false);
    }

    /// <summary>Hides the widget once traffic stayed below the threshold for the idle time.</summary>
    private void ApplyIdleVisibility(NetworkSpeedSample sample)
    {
        var settings = ServiceContainer.Settings.SpeedMeter;

        if (!settings.HideWhenIdle)
        {
            if (_idleHidden)
            {
                _idleHidden = false;
                _widget?.SetIdleHidden(false);
            }

            _idleSince = null;
            return;
        }

        var activeBytes = sample.BytesDownPerSec + sample.BytesUpPerSec;
        var threshold = Math.Max(1, settings.IdleThresholdKBps) * 1024;

        if (activeBytes > threshold)
        {
            _idleSince = null;

            if (_idleHidden)
            {
                _idleHidden = false;
                _widget?.SetIdleHidden(false);
            }

            return;
        }

        _idleSince ??= DateTime.UtcNow;

        if (!_idleHidden
            && (DateTime.UtcNow - _idleSince.Value).TotalSeconds >= Math.Max(1, settings.IdleSeconds))
        {
            _idleHidden = true;
            _widget?.SetIdleHidden(true);
            return;
        }

        // Moving the mouse into its former spot brings an idle-hidden widget back.
        if (_idleHidden && _widget?.ContainsCursor() == true)
        {
            _idleHidden = false;
            _idleSince = null;
            _widget?.SetIdleHidden(false);
        }
    }

    private void ApplyDisconnectedVisibility()
    {
        var settings = ServiceContainer.Settings.SpeedMeter;
        _widget?.SetDisconnectedHidden(settings.HideWhenDisconnected && !_connectivity.IsOnline);
    }

    /// <summary>Shows or hides the details flyout. Opening it starts the quality pings.</summary>
    public void ToggleFlyout()
    {
        if (_flyout is not null)
        {
            CloseFlyout();
            return;
        }

        try
        {
            var flyout = new NetworkFlyoutWindow();
            _flyout = flyout;

            flyout.Closed += (_, _) =>
            {
                if (_flyout == flyout) _flyout = null;
                StopQuality();
            };

            flyout.PauseToggled += (_, paused) =>
            {
                IsPaused = paused;
                flyout.SetPaused(paused);
            };

            flyout.Activate();
            flyout.RefreshDetails();
            flyout.SetPaused(IsPaused);
            flyout.SetSessionTotals(_sessionDown, _sessionUp);

            var bounds = _widget?.GetBounds();
            if (bounds is { } value) flyout.PlaceNear(value.Position, value.Size);

            StartQuality();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SpeedMeter] Flyout error: {ex}");
            _flyout = null;
        }
    }

    public void CloseFlyout()
    {
        try
        {
            _flyout?.Close();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SpeedMeter] Flyout close error: {ex.Message}");
        }

        _flyout = null;
        StopQuality();
    }

    private void StartQuality()
    {
        _quality ??= new QualityMonitor(_dispatcher);
        _quality.Updated -= OnQualityUpdated;
        _quality.Updated += OnQualityUpdated;
        _quality.Start();
    }

    private void StopQuality()
    {
        if (_quality is null) return;

        _quality.Updated -= OnQualityUpdated;
        _quality.Stop();
    }

    private void OnQualityUpdated(object? sender, QualityStats stats) => _flyout?.SetQuality(stats);

    /// <summary>Moves the widget back to its default corner and saves that position.</summary>
    public void ResetWidgetPosition()
    {
        if (_widget is null)
        {
            var settings = ServiceContainer.Settings.SpeedMeter;
            settings.PositionPercentX = 98;
            settings.PositionPercentY = 90;
            settings.MonitorId = null;
            ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
            return;
        }

        _widget.ResetPosition();
        ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
    }

    /// <summary>
    /// Registers the show/hide hotkey. It stays registered while the widget is off so the same
    /// shortcut can bring it back.
    /// </summary>
    public void RegisterHotkey()
    {
        UnregisterHotkey();

        var binding = ServiceContainer.Settings.SpeedMeter.ToggleHotkey;
        if (binding is null || binding.VirtualKey == 0) return;

        _hotkeyId = ServiceContainer.HotkeyService.RegisterHotkey(
            (Windows.Win32.UI.Input.KeyboardAndMouse.HOT_KEY_MODIFIERS)binding.Modifiers,
            binding.VirtualKey,
            () => _dispatcher.TryEnqueue(() =>
            {
                // While it is on, the shortcut first brings a hidden widget back instead of hiding it.
                if (ServiceContainer.Settings.SpeedMeter.Enabled && _idleHidden)
                {
                    RevealWidget();
                    return;
                }

                ServiceContainer.SetSpeedMeterEnabled(!ServiceContainer.Settings.SpeedMeter.Enabled);
            }));
    }

    public void UnregisterHotkey()
    {
        if (_hotkeyId <= 0) return;

        ServiceContainer.HotkeyService.UnregisterHotkey(_hotkeyId);
        _hotkeyId = -1;
    }

    private void EnsureWidget()
    {
        if (_widget is not null) return;

        try
        {
            _widget = new SpeedWidgetWindow();
            _widget.Closed += (_, _) => _widget = null;
            _widget.Activate();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SpeedMeter] Widget create error: {ex}");
            _widget = null;
        }
    }

    /// <summary>Connection alerts: debounced by the monitor, formatted here.</summary>
    private void OnConnectionChanged(object? sender, bool online)
    {
        var alerts = ServiceContainer.Settings.SpeedMeter.Alerts;
        var adapter = _connectivity.CurrentProfileName;

        if (online)
        {
            var outage = _connectivity.Outages.FirstOrDefault();
            var duration = outage?.Duration ?? TimeSpan.Zero;

            if (duration.TotalSeconds < alerts.MinOutageToAnnounceSeconds) return;

            var parts = new System.Collections.Generic.List<string>();
            if (alerts.ShowOutageDuration) parts.Add($"Offline for {FormatDuration(duration)}");
            if (alerts.ShowAdapterName && !string.IsNullOrEmpty(adapter)) parts.Add(adapter);

            _toasts.Show(false, parts.Count > 0 ? string.Join(" · ", parts) : "The internet connection is back");
        }
        else
        {
            _toasts.Show(true, alerts.ShowAdapterName && !string.IsNullOrEmpty(adapter)
                ? adapter
                : "The internet connection dropped");
        }
    }

    /// <summary>Writes the usage file once a minute and fires cap warnings once per period.</summary>
    private void RefreshUsage()
    {
        _usage.FlushIfDue(DateTime.Now);
        CheckCaps();
    }

    private const double Gigabyte = 1024d * 1024d * 1024d;

    private void CheckCaps()
    {
        var settings = ServiceContainer.Settings.SpeedMeter;
        var adapter = settings.CapAdapterId;

        if (settings.DailyCapGb is > 0)
        {
            var capBytes = settings.DailyCapGb.Value * Gigabyte;
            var used = _usage.Today(adapter);

            CheckCap(
                used.Down + used.Up,
                capBytes,
                $"{DateTime.Today:yyyy-MM-dd}",
                settings.DailyCapGb.Value,
                _usage.LastDailyCapAlert,
                key => _usage.MarkDailyCapAlert(key),
                "Daily data cap");
        }

        if (settings.MonthlyCapGb is > 0)
        {
            var capBytes = settings.MonthlyCapGb.Value * Gigabyte;
            var start = UsageStore.MonthStart(DateTime.Today, settings.MonthlyResetDay);
            var used = _usage.Total(start, DateTime.Today.AddDays(1), adapter);

            CheckCap(
                used.Down + used.Up,
                capBytes,
                $"{start:yyyy-MM-dd}",
                settings.MonthlyCapGb.Value,
                _usage.LastMonthlyCapAlert,
                key => _usage.MarkMonthlyCapAlert(key),
                "Monthly data cap");
        }
    }

    private void CheckCap(
        long usedBytes,
        double capBytes,
        string period,
        double capGb,
        string? lastAlert,
        Action<string> markAlert,
        string title)
    {
        if (capBytes <= 0) return;

        var ratio = usedBytes / capBytes;
        var threshold = ratio >= 1 ? 100 : ratio >= 0.8 ? 80 : 0;
        if (threshold == 0) return;

        var key = $"{period}|{threshold}";
        if (string.Equals(lastAlert, key, StringComparison.Ordinal)) return;

        markAlert(key);
        _usage.FlushIfDue(DateTime.Now, force: true);

        _toasts.ShowWarning(
            title,
            $"{FormatBytes(usedBytes)} of {capGb:F0} GB used ({threshold}%)");
    }

    private static string FormatDuration(TimeSpan duration)
    {
        if (duration.TotalHours >= 1) return $"{(int)duration.TotalHours} h {duration.Minutes} min";
        if (duration.TotalMinutes >= 1) return $"{(int)duration.TotalMinutes} min {duration.Seconds} s";
        return $"{(int)duration.TotalSeconds} s";
    }

    private void SampleOnce()
    {
        // One read at a time; the provider keeps per-adapter baselines between ticks.
        if (Interlocked.Exchange(ref _sampling, 1) == 1) return;

        if (IsPaused)
        {
            Volatile.Write(ref _sampling, 0);
            return;
        }

        var intervalSeconds = Math.Clamp(ServiceContainer.Settings.SpeedMeter.IntervalSeconds, 0.5, 2.0);

        _ = Task.Run(async () =>
        {
            try
            {
                var sample = _provider.Sample();

                if (ServiceContainer.Settings.SpeedMeter.TrackUsage)
                {
                    _usage.AddBytes(
                        sample.AdapterId,
                        sample.AdapterName,
                        (long)(sample.BytesDownPerSec * intervalSeconds),
                        (long)(sample.BytesUpPerSec * intervalSeconds),
                        DateTime.Now);
                }

                // The metered/VPN flags rarely change; checking them about every half minute is enough.
                if (_meterTick++ % 30 == 0)
                {
                    _metered = ReadMetered();
                    _vpn = NetworkDetailsProvider.Read().IsVpn;
                }

                var stats = _systemStats.TrackCpu || _systemStats.TrackRam || _systemStats.TrackDisk
                            || _systemStats.TrackGpu || _systemStats.TrackBattery
                    ? _systemStats.Sample()
                    : SystemStats.Empty;

                // Per-process deltas are cheap (no WMI), but there is no point in reading them
                // when neither the ticker nor a warning message needs the process name. Every second
                // tick is enough to name the busiest app.
                var needTopApps = ServiceContainer.Settings.SpeedMeter.ShowTopApps ||
                                  ServiceContainer.Settings.SpeedMeter.WarnNotifications;

                TopAppsStats topApps = TopAppsStats.Empty;
                if (needTopApps && ++_topTick % 2 == 0)
                {
                    topApps = _topApps.Sample();
                    if (ServiceContainer.Settings.SpeedMeter.ShowTopApps &&
                        ServiceContainer.Settings.SpeedMeter.TopAppsNetwork)
                    {
                        var speedSettings = ServiceContainer.Settings.SpeedMeter;
                        var (netTop, netList) = _perAppNetwork.Sample(
                            sample.BytesDownPerSec + sample.BytesUpPerSec,
                            speedSettings.Units,
                            speedSettings.Decimals);
                        topApps = topApps.WithNetwork(netTop, netList);
                    }
                    _lastTopApps = topApps;
                }
                else if (needTopApps)
                {
                    topApps = _lastTopApps;
                }

                await CheckWarningsAsync(stats, sample, topApps);
                CheckBattery(stats);

                _dispatcher.TryEnqueue(() =>
                {
                    _sessionDown += (long)(sample.BytesDownPerSec * intervalSeconds);
                    _sessionUp += (long)(sample.BytesUpPerSec * intervalSeconds);

                    _widget?.Update(sample);
                    _widget?.SetStats(stats);
                    _widget?.SetTopApps(topApps);

                    var (todayDown, todayUp) = _usage.Today();

                    _widget?.SetUsage(todayDown, todayUp, _metered, _vpn);

                    _flyout?.Update(sample);
                    _flyout?.SetSessionTotals(_sessionDown, _sessionUp);
                    _flyout?.SetTodayTotals(todayDown, todayUp);

                    RefreshUsage();
                    StatsUpdated?.Invoke(this, stats);

                    // Step aside for full-screen apps and videos, then come back afterwards.
                    var hide = ServiceContainer.Settings.SpeedMeter.HideInFullscreen
                               && FullscreenDetector.IsFullscreenAppActive();
                    _widget?.SetFullscreenHidden(hide);

                    ApplyIdleVisibility(sample);
                    ApplyDisconnectedVisibility();

                    SampleUpdated?.Invoke(this, sample);
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[SpeedMeter] Sample error: {ex.Message}");
            }
            finally
            {
                Volatile.Write(ref _sampling, 0);
            }
        });
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double value = bytes;
        var index = 0;

        while (value >= 1024 && index < units.Length - 1)
        {
            value /= 1024;
            index++;
        }

        return $"{value.ToString(index == 0 ? "F0" : "F1")} {units[index]}";
    }

    // ── Warnings and battery alerts ─────────────────────────────────────────

    /// <summary>
    /// Fires one toast when a value crosses its warning threshold and re-arms once it drops back
    /// below 90% of that threshold, so a value hovering at the limit does not spam.
    /// </summary>
    private async Task CheckWarningsAsync(SystemStats stats, NetworkSpeedSample sample, TopAppsStats topApps)
    {
        var settings = ServiceContainer.Settings.SpeedMeter;
        if (!settings.WarnNotifications) return;

        var excluded = settings.WarnExcludedApps ?? new();

        CheckPercent("cpu",  stats.CpuPercent,  settings.WarnCpuPercent,  "CPU",      topApps.Cpu?.Name,  excluded);
        CheckPercent("ram",  stats.RamPercent,  settings.WarnRamPercent,  "RAM",      topApps.Ram?.Name,  excluded);
        CheckPercent("disk", stats.DiskPercent, settings.WarnDiskPercent, "disk",     topApps.Disk?.Name, excluded);
        CheckPercent("gpu",  stats.GpuPercent,  settings.WarnGpuPercent,  "GPU",      topApps.Gpu?.Name,  excluded);

        await CheckSpeedAsync("down", sample.BytesDownPerSec, settings.WarnDownMbps, settings.Units, "download", isDownload: true,  excluded);
        await CheckSpeedAsync("up",   sample.BytesUpPerSec,  settings.WarnUpMbps,   settings.Units, "upload",   isDownload: false, excluded);
    }

    private static bool IsAppExcluded(string? appName, List<string> excluded)
        => !string.IsNullOrWhiteSpace(appName)
           && excluded.Any(e => string.Equals(e, appName, StringComparison.OrdinalIgnoreCase));

    private void CheckPercent(string id, double? value, int limit, string label, string? app, List<string> excluded)
    {
        if (value is not { } current || limit <= 0) return;

        if (current < limit)
        {
            if (current < limit * 0.9) _warningsFired.Remove(id);
            return;
        }

        // An exempt app must not swallow the warning: leave it unannounced so the next window, which
        // may belong to another app, can still alert. Marking it fired here silenced high CPU and
        // RAM alerts for the rest of the session, because the mark only clears below 90% of the limit.
        if (IsAppExcluded(app, excluded)) return;

        if (!_warningsFired.Add(id)) return;

        var title = string.IsNullOrWhiteSpace(app)
            ? $"High {label} usage"
            : $"{app} is using high {label}";

        ShowWarning(title, $"{current:F0}% · warning at {limit}%", id, app);
    }

    private async Task CheckSpeedAsync(string id, double bytesPerSec, int limit, string? units, string label, bool isDownload, List<string> excluded)
    {
        if (limit <= 0) return;

        var isBytes = string.Equals(units, "Bytes", StringComparison.OrdinalIgnoreCase);
        var current = isBytes
            ? bytesPerSec / (1024d * 1024d)
            : bytesPerSec * 8 / 1_000_000d;
        var unit = isBytes ? "MBps" : "Mbps";

        if (current < limit)
        {
            if (current < limit * 0.9) _warningsFired.Remove(id);
            return;
        }

        if (!_warningsFired.Add(id)) return;

        string? app = null;
        try
        {
            app = await AppBandwidthProvider.FindTopAppAsync(isDownload);
        }
        catch
        {
            // Fall back to generic warning title if attribution lookup fails.
        }

        // Skip the toast if the responsible app is on the exclusion list
        if (IsAppExcluded(app, excluded)) return;

        var title = string.IsNullOrWhiteSpace(app)
            ? $"High {label} usage"
            : $"{app} is using high {label}";

        ShowWarning(title, $"{current:F1} {unit} · warning above {limit} {unit}", id, app);
    }

    /// <summary>
    /// One toast per configured battery level. Every level the reading crossed fires, but only the
    /// level nearest the current reading actually toasts, so a jump (wake from sleep at 45%) still
    /// produces a single message instead of one per level. Discharging levels are user values such
    /// as 50, 20, 10; charging levels are like 50, 70, 100.
    /// </summary>
    private void CheckBattery(SystemStats stats)
    {
        var settings = ServiceContainer.Settings.SpeedMeter;
        if (!settings.BatteryAlerts || stats.BatteryPercent is not { } percent) return;

        var previous = _lastBatteryPercent;
        var previousAc = _lastBatteryOnAc;
        var onAc = stats.BatteryOnAc;

        _lastBatteryPercent = percent;
        _lastBatteryOnAc = onAc;

        // Plug in / unplug is always worth a toast, whatever the levels are.
        if (previousAc is { } wasOnAc && wasOnAc != onAc)
        {
            ShowWarning(onAc ? "Charger connected" : "Running on battery",
                onAc ? $"Charging · {percent}%" : $"{percent}% remaining",
                new[] { onAc ? BatteryChargingBadge : BatteryBadge });
        }

        if (previous is not { } before) return;

        if (onAc)
        {
            // Highest level crossed on the way up: 45% -> 75% with 50 and 70 set announces 70%.
            var reached = settings.BatteryHighPercents
                .Select(level => Math.Clamp(level, 1, 100))
                .Where(level => before < level && percent >= level)
                .DefaultIfEmpty(int.MinValue)
                .Max();

            if (reached != int.MinValue)
            {
                ShowWarning($"Battery charged {reached}%",
                    $"{percent}% and charging — unplug whenever you like",
                    new[] { BatteryChargingBadge });
            }
        }
        else
        {
            // Lowest level crossed on the way down: 85% -> 45% with 80 and 50 set announces 50%.
            var reached = settings.BatteryLowPercents
                .Select(level => Math.Clamp(level, 1, 99))
                .Where(level => before > level && percent <= level)
                .DefaultIfEmpty(int.MaxValue)
                .Min();

            if (reached != int.MaxValue)
            {
                ShowWarning($"Battery discharged to {reached}%",
                    $"{percent}% remaining — plug in the charger",
                    new[] { BatteryBadge });
            }
        }
    }

    private static readonly CustomNotificationBadge BatteryBadge = new("Battery", "\uE83F");
    private static readonly CustomNotificationBadge BatteryChargingBadge = new("Charging", "\uE83E");

    private void ShowWarning(string title, string subtitle, IReadOnlyList<CustomNotificationBadge>? badges = null)
        => _dispatcher.TryEnqueue(() => _toasts.ShowWarning(title, subtitle, badges));

    /// <summary>
    /// Resource-warning overload: routes CPU / RAM / disk / GPU / network speed alerts
    /// through <see cref="ConnectionToastService.ShowResourceWarning"/> so the richer
    /// toast with metric badges and an "Add to exception list" button is shown.
    /// Battery / data-cap alerts still use the plain overload above.
    /// </summary>
    private void ShowWarning(string title, string subtitle, string metricId, string? appName)
        => _dispatcher.TryEnqueue(() =>
            _toasts.ShowResourceWarning(title, subtitle, appName, appPath: null,
                metrics: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { metricId }));

    /// <summary>Windows reports fixed/variable cost connections (mobile broadband, metered Wi-Fi).</summary>
    private static bool ReadMetered()
    {
        try
        {
            var cost = Windows.Networking.Connectivity.NetworkInformation
                .GetInternetConnectionProfile()
                ?.GetConnectionCost();

            return cost?.NetworkCostType is Windows.Networking.Connectivity.NetworkCostType.Fixed
                or Windows.Networking.Connectivity.NetworkCostType.Variable;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void Dispose() => Stop();
}
