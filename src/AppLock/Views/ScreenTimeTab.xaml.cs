using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AppLock.Models;
using AppLock.Services;
using AppLock.Services.ScreenTime;
using AppLock.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Navigation;

namespace AppLock.Views;

/// <summary>
/// Section 2 of the Screen Time spec: range bar, summary cards, chart, app list and status line.
/// All actions that weaken a limit go through the existing password/Hello verification.
/// </summary>
public sealed partial class ScreenTimeTab : UserControl
{
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private bool _consentChecked;

    public ScreenTimeViewModel ViewModel { get; }

    public ScreenTimeTab()
    {
        ViewModel = new ScreenTimeViewModel();
        InitializeComponent();

        ViewModel.ChartChanged += (_, _) => UpdateChart();
        BarChart.DayClicked += (_, day) =>
        {
            ViewModel.SelectDay(day);
            RefreshView();
        };

        // A day in the month heat map opens that day, the same way a week bar does.
        MonthHeat.DaySelected += (_, day) =>
        {
            ViewModel.SelectDay(day);
            RangeSelector.SelectedIndex = 0;
            RefreshView();
        };

        Loaded += (_, _) =>
        {
            RefreshView();
            _refreshTimer.Start();
        };

        Unloaded += (_, _) => _refreshTimer.Stop();
        _refreshTimer.Tick += (_, _) =>
        {
            if (IsLoaded) RefreshView();
        };
    }

    /// <summary>Called when the Protection page selects the Screen Time tab.</summary>
    public async Task OnActivatedAsync()
    {
        RefreshView();
        _refreshTimer.Start();

        if (ViewModel.Settings.ConsentShown || _consentChecked || XamlRoot == null)
            return;

        _consentChecked = true;
        await ShowConsentAsync();
        RefreshView();
    }

    private void RefreshView()
    {
        ViewModel.Refresh();
        UpdateChart();
    }

    private void UpdateChart()
    {
        bool month = ViewModel.IsMonthView;
        BarChart.Visibility = month ? Visibility.Collapsed : Visibility.Visible;
        MonthHeat.Visibility = month ? Visibility.Visible : Visibility.Collapsed;

        ChartSubtitle.Text = ViewModel.RangeKind switch
        {
            UsageRangeKind.Today => "Hours of the day",
            UsageRangeKind.Week => "Daily total",
            _ => "Click a day to open it"
        };

        if (month)
            MonthHeat.SetDays(ViewModel.MonthDays, DateOnly.FromDateTime(DateTime.Now));
        else
            BarChart.SetBars(ViewModel.Bars, ViewModel.ChartMax, ViewModel.AverageLine);

        DonutChart.SetSlices(ViewModel.DonutSlices, ViewModel.DonutCenterValue, ViewModel.DonutCenterLabel);

        NextButton.IsEnabled = ViewModel.CanGoNext;
        ShowHiddenMenuItem.IsChecked = ViewModel.ShowHidden;

        TrackingOffBar.IsOpen = !ViewModel.IsTrackingEnabled;
        ProtectionOffBar.IsOpen = !ViewModel.IsProtectionEnabled;

        MostUsedTile.Background = UsagePalette.BrushFor(ViewModel.MostUsedColorIndex);
        MostUsedInitial.Text = string.IsNullOrEmpty(ViewModel.MostUsedName) || ViewModel.MostUsedName == "—"
            ? "—"
            : ViewModel.MostUsedName.Substring(0, 1).ToUpperInvariant();
    }

    // ── Range bar ─────────────────────────────────────────────────────────────

    private void RangeSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;

        ViewModel.SetRange((UsageRangeKind)Math.Clamp(RangeSelector.SelectedIndex, 0, 2));
        RefreshView();
    }

    private void PreviousButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.Shift(-1);
        RefreshView();
    }

    private void NextButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.Shift(1);
        RefreshView();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        => ViewModel.SearchText = SearchBox.Text;

    private void ShowAll_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ShowAll();
        UpdateChart();
    }

    private void ShowHidden_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ToggleShowHidden();
        UpdateChart();
    }

    // ── Consent and settings ──────────────────────────────────────────────────

    private async Task ShowConsentAsync()
    {
        var dialog = new ContentDialog
        {
            Title = "Screen Time",
            Content = new TextBlock
            {
                Text = "AppLock can record which app is in front and for how long, so you can see your screen time and set limits. " +
                       "This is stored only on this PC. Window titles and website addresses are not recorded.",
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 440
            },
            PrimaryButtonText = "Turn on",
            CloseButtonText = "Not now",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
            RequestedTheme = ServiceContainer.CurrentTheme
        };

        var result = await dialog.ShowAsync();

        var settings = ViewModel.Settings;
        settings.ConsentShown = true;
        settings.TrackingEnabled = result == ContentDialogResult.Primary;
        ServiceContainer.ScreenTimeService.Save();

        if (result == ContentDialogResult.Primary)
            ServiceContainer.NotificationService.ShowSuccess("Screen Time", "Tracking is on. Only the app in front counts, and only while you are active.");
    }

    private void TurnOnTracking_Click(object sender, RoutedEventArgs e)
    {
        var settings = ViewModel.Settings;
        settings.TrackingEnabled = true;
        settings.ConsentShown = true;
        ServiceContainer.ScreenTimeService.Save();
        RefreshView();
    }

    private async void Settings_Click(object sender, RoutedEventArgs e)
        => await ShowSettingsAsync();

    private async Task ShowSettingsAsync()
    {
        var settings = ViewModel.Settings;
        int oldRetention = settings.RetentionDays;
        bool oldTitles = settings.RememberWindowTitles;

        static Border MakeSettingRow(string title, string? description, FrameworkElement control)
        {
            var grid = new Grid { ColumnSpacing = 16 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var textStack = new StackPanel
            {
                Spacing = 2,
                VerticalAlignment = VerticalAlignment.Center
            };
            textStack.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 13.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            });
            if (!string.IsNullOrEmpty(description))
            {
                textStack.Children.Add(new TextBlock
                {
                    Text = description,
                    FontSize = 11.5,
                    Foreground = UsagePalette.SecondaryText,
                    TextWrapping = TextWrapping.Wrap
                });
            }

            Grid.SetColumn(textStack, 0);
            Grid.SetColumn(control, 1);
            control.VerticalAlignment = VerticalAlignment.Center;
            control.HorizontalAlignment = HorizontalAlignment.Right;

            grid.Children.Add(textStack);
            grid.Children.Add(control);

            return new Border
            {
                Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
                BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(14, 10, 14, 10),
                Child = grid
            };
        }

        static TextBlock MakeSectionHeader(string text, bool first = false) => new()
        {
            Text = text,
            FontSize = 11,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = UsagePalette.SecondaryText,
            Margin = new Thickness(2, first ? 0 : 8, 0, 2)
        };

        static ToggleSwitch MakeRightToggle(bool isOn) => new()
        {
            OnContent = string.Empty,
            OffContent = string.Empty,
            MinWidth = 0,
            IsOn = isOn
        };

        var tracking = MakeRightToggle(settings.TrackingEnabled);

        var idleOptions = new (int Seconds, string Label)[]
        {
            (30, "30 seconds"), (60, "1 minute"), (120, "2 minutes"),
            (300, "5 minutes"), (600, "10 minutes"), (900, "15 minutes")
        };
        var idle = new ComboBox
        {
            MinWidth = 136
        };
        foreach (var option in idleOptions) idle.Items.Add(option.Label);
        idle.SelectedIndex = Math.Max(0, Array.FindIndex(idleOptions, o => o.Seconds == settings.EffectiveIdlePauseSeconds));

        var media = MakeRightToggle(settings.CountWhileMediaPlaying);

        var retentionOptions = new (int Days, string Label)[]
        {
            (30, "30 days"), (90, "90 days"), (365, "1 year"), (0, "Forever")
        };
        var retention = new ComboBox
        {
            MinWidth = 136
        };
        foreach (var option in retentionOptions) retention.Items.Add(option.Label);
        retention.SelectedIndex = Math.Max(0, Array.FindIndex(retentionOptions, o => o.Days == settings.RetentionDays));

        var titles = MakeRightToggle(settings.RememberWindowTitles);
        var warnings = MakeRightToggle(settings.LimitWarningsEnabled);
        var startWithWindows = MakeRightToggle(SafeStartupEnabled());

        var noteText = new TextBlock
        {
            Text = "Screen time is only recorded while AppLock is running. Titles can contain private information such as document names; " +
                   "they are stored only on this PC. The idle setting is also used by daily limits.",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = UsagePalette.SecondaryText
        };
        var note = new Border
        {
            Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
            BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 6, 0, 0),
            Child = noteText
        };

        var panel = new StackPanel { Spacing = 8, MinWidth = 420 };
        panel.Children.Add(MakeSectionHeader("TRACKING", first: true));
        panel.Children.Add(MakeSettingRow("Tracking", "Record active app usage locally on this PC.", tracking));
        panel.Children.Add(MakeSettingRow("Count as idle after", "Pause tracking when there is no input.", idle));
        panel.Children.Add(MakeSettingRow("Keep media active", "Count watching videos and listening as active time.", media));

        panel.Children.Add(MakeSectionHeader("HISTORY & PRIVACY"));
        panel.Children.Add(MakeSettingRow("Keep history for", "Automatically remove older usage records.", retention));
        panel.Children.Add(MakeSettingRow("Remember window titles", "Store window titles for more detailed breakdowns.", titles));

        panel.Children.Add(MakeSectionHeader("LIMITS & STARTUP"));
        panel.Children.Add(MakeSettingRow("Limit warnings", "Notify before you reach a daily app limit.", warnings));
        panel.Children.Add(MakeSettingRow("Start AppLock with Windows", "Keep tracking available after you sign in.", startWithWindows));

        // Excluded apps section (view & restore apps excluded from tracking)
        panel.Children.Add(MakeSectionHeader("EXCLUDED APPS"));
        var excludedPanel = new StackPanel { Spacing = 6 };
        var storedAppLookup = ServiceContainer.ScreenTimeService.Store
            .GetApps()
            .ToDictionary(a => a.AppKey, a => a.DisplayName, StringComparer.OrdinalIgnoreCase);

        void RebuildExcludedList()
        {
            excludedPanel.Children.Clear();
            if (settings.ExcludedAppKeys.Count == 0)
            {
                excludedPanel.Children.Add(new Border
                {
                    Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
                    BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(14, 10, 14, 10),
                    Child = new TextBlock
                    {
                        Text = "No excluded apps. Use the three-dot menu on any app row to exclude it from tracking.",
                        FontSize = 12,
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = UsagePalette.SecondaryText
                    }
                });
                return;
            }

            foreach (string key in settings.ExcludedAppKeys.ToList())
            {
                string displayName = storedAppLookup.TryGetValue(key, out var name) && !string.IsNullOrWhiteSpace(name)
                    ? name
                    : key;

                var rowGrid = new Grid { ColumnSpacing = 12 };
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var info = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
                info.Children.Add(new TextBlock
                {
                    Text = displayName,
                    FontSize = 13,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                if (!string.Equals(displayName, key, StringComparison.OrdinalIgnoreCase))
                {
                    info.Children.Add(new TextBlock
                    {
                        Text = key,
                        FontSize = 11,
                        Foreground = UsagePalette.SecondaryText,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                }
                Grid.SetColumn(info, 0);
                rowGrid.Children.Add(info);

                var restoreBtn = new Button
                {
                    Content = "Track again",
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(10, 4, 10, 4),
                    VerticalAlignment = VerticalAlignment.Center
                };
                string capturedKey = key;
                restoreBtn.Click += (_, _) =>
                {
                    settings.ExcludedAppKeys.RemoveAll(k => string.Equals(k, capturedKey, StringComparison.OrdinalIgnoreCase));
                    ServiceContainer.ScreenTimeService.Save();
                    RebuildExcludedList();
                    RefreshView();
                };
                Grid.SetColumn(restoreBtn, 1);
                rowGrid.Children.Add(restoreBtn);

                excludedPanel.Children.Add(new Border
                {
                    Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
                    BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(14, 9, 14, 9),
                    Child = rowGrid
                });
            }
        }

        RebuildExcludedList();
        panel.Children.Add(excludedPanel);

        panel.Children.Add(note);

        var dialog = new ContentDialog
        {
            Title = "Screen Time settings",
            Content = new ScrollViewer
            {
                Content = panel,
                Padding = new Thickness(0, 0, 12, 0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                MaxHeight = 520
            },
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
            RequestedTheme = ServiceContainer.CurrentTheme
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;

        int newRetention = retentionOptions[Math.Clamp(retention.SelectedIndex, 0, retentionOptions.Length - 1)].Days;
        bool newTitles = titles.IsOn;

        bool shortening = newRetention > 0 && (oldRetention == 0 || newRetention < oldRetention);
        bool deletingTitles = oldTitles && !newTitles;

        if (shortening || deletingTitles)
        {
            if (!await EnsureAuthAsync("Confirm shortening your screen time history"))
                return;
        }

        settings.TrackingEnabled = tracking.IsOn;
        settings.ConsentShown = true;
        settings.IdlePauseSeconds = idleOptions[Math.Clamp(idle.SelectedIndex, 0, idleOptions.Length - 1)].Seconds;
        settings.CountWhileMediaPlaying = media.IsOn;
        settings.RetentionDays = newRetention;
        settings.RememberWindowTitles = newTitles;
        settings.LimitWarningsEnabled = warnings.IsOn;

        ServiceContainer.ScreenTimeService.Save();

        if (deletingTitles)
            ServiceContainer.ScreenTimeService.Store.ClearTitles();

        if (shortening)
            ServiceContainer.ScreenTimeService.Store.Prune(newRetention);

        try
        {
            if (SafeStartupEnabled() != startWithWindows.IsOn)
                ServiceContainer.StartupService.SetStartupEnabled(startWithWindows.IsOn);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ScreenTime] start-with-Windows change failed: {ex.Message}");
        }

        RefreshView();
    }

    private static bool SafeStartupEnabled()
    {
        try
        {
            return ServiceContainer.StartupService.IsStartupEnabled();
        }
        catch
        {
            return false;
        }
    }

    // ── App row actions ───────────────────────────────────────────────────────

    private async void AppList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is AppUsageRowViewModel row)
            await ShowDetailAsync(row);
    }

    private void RowMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: AppUsageRowViewModel row } button)
            return;

        var flyout = new MenuFlyout();

        var limitItem = new MenuFlyoutItem { Text = row.HasLimit ? "Edit limit…" : "Set limit…" };
        limitItem.Click += async (_, _) => await ShowLimitDialogAsync(row);
        flyout.Items.Add(limitItem);

        if (row.HasLimit)
        {
            var removeItem = new MenuFlyoutItem { Text = "Remove limit" };
            removeItem.Click += async (_, _) => await RemoveLimitAsync(row);
            flyout.Items.Add(removeItem);
        }

        flyout.Items.Add(new MenuFlyoutSeparator());

        var lockItem = new MenuFlyoutItem { Text = "Lock this app" };
        lockItem.Click += (_, _) => LockThisApp(row);
        flyout.Items.Add(lockItem);

        var hideItem = new MenuFlyoutItem { Text = row.IsHidden ? "Show in lists" : "Hide from lists" };
        hideItem.Click += (_, _) => ToggleHide(row);
        flyout.Items.Add(hideItem);

        var excludeItem = new MenuFlyoutItem
        {
            Text = "Exclude from tracking",
            IsEnabled = row.CanExclude
        };
        ToolTipService.SetToolTip(excludeItem, row.CanExclude
            ? "Stop recording this app. It will not count toward limits either."
            : "Remove the limit first");
        excludeItem.Click += (_, _) => ExcludeFromTracking(row);
        flyout.Items.Add(excludeItem);

        flyout.ShowAt(button);
    }

    private static string CleanWindowTitleForDisplay(string rawTitle)
    {
        if (string.IsNullOrWhiteSpace(rawTitle)) return "Untitled";
        string t = rawTitle.Trim();

        // Strip common trailing browser suffixes for cleaner scanning (full title remains in tooltip).
        foreach (var suffix in new[]
        {
            " - Microsoft​ Edge",
            " - Microsoft Edge",
            " - Google Chrome",
            " - Mozilla Firefox",
            " - Brave",
            " - Opera",
            " - Vivaldi"
        })
        {
            if (t.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                t = t[..^suffix.Length].TrimEnd();
                break;
            }
        }

        // Remove profile suffix like " - Personal" or " - Work"
        foreach (var profile in new[] { " - Personal", " - Work" })
        {
            if (t.EndsWith(profile, StringComparison.OrdinalIgnoreCase))
            {
                t = t[..^profile.Length].TrimEnd();
                break;
            }
        }

        // Remove " and N more pages" suffix added by Edge
        t = System.Text.RegularExpressions.Regex.Replace(
            t,
            @"\s+and\s+\d+\s+more\s+pages?$",
            string.Empty,
            System.Text.RegularExpressions.RegexOptions.IgnoreCase).TrimEnd();

        return string.IsNullOrWhiteSpace(t) ? rawTitle.Trim() : t;
    }

    private async Task ShowDetailAsync(AppUsageRowViewModel row)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var week = ServiceContainer.ScreenTimeService.Store
            .GetAppDayStats(today.AddDays(-6), today, row.AppKey)
            .OrderByDescending(d => d.Day)
            .ToList();
        var range = new UsageRange(ViewModel.RangeKind, ViewModel.AnchorDate);
        bool rememberTitles = ViewModel.Settings.RememberWindowTitles;
        var titles = rememberTitles
            ? ServiceContainer.ScreenTimeService.Store.GetWindowTitles(range.From, range.To, row.AppKey, limit: 8)
            : Array.Empty<ScreenTimeStore.WindowTitleRow>();

        static Microsoft.UI.Xaml.Media.Brush? ResBrush(string key) =>
            Application.Current.Resources.TryGetValue(key, out var val) && val is Microsoft.UI.Xaml.Media.Brush b ? b : null;

        var cardBg = ResBrush("CardBackgroundFillColorDefaultBrush");
        var cardBorder = ResBrush("CardStrokeColorDefaultBrush");
        var subtleBg = ResBrush("SubtleFillColorSecondaryBrush") ?? cardBg;
        var dividerBrush = ResBrush("DividerStrokeColorDefaultBrush");
        var primaryTextBrush = ResBrush("TextFillColorPrimaryBrush");
        var accentBrush = ResBrush("AccentFillColorDefaultBrush") ?? primaryTextBrush;

        static TextBlock MakeSectionLabel(string text) => new()
        {
            Text = text,
            FontSize = 11,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = UsagePalette.SecondaryText,
            Margin = new Thickness(2, 6, 0, 0)
        };

        var root = new StackPanel { Spacing = 10, MinWidth = 440, MaxWidth = 480 };

        // ── Summary stat cards ──
        var statsGrid = new Grid { ColumnSpacing = 8 };
        statsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (row.HasLimit)
            statsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        Border MakeStatCard(string label, string value, Microsoft.UI.Xaml.Media.Brush? valueBrush = null)
        {
            var stack = new StackPanel { Spacing = 2 };
            stack.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 11,
                Foreground = UsagePalette.SecondaryText
            });
            stack.Children.Add(new TextBlock
            {
                Text = value,
                FontSize = 16,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = valueBrush ?? primaryTextBrush,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            return new Border
            {
                Background = subtleBg,
                BorderBrush = cardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 10, 12, 10),
                Child = stack
            };
        }

        var timeCard = MakeStatCard("Time used", UsageFormat.Duration(row.Seconds));
        Grid.SetColumn(timeCard, 0);
        statsGrid.Children.Add(timeCard);

        string opensValue = row.OpensText
            .Replace(" opens", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace(" open", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Trim();
        var opensCard = MakeStatCard("Opens", string.IsNullOrEmpty(opensValue) ? row.OpensText : opensValue);
        Grid.SetColumn(opensCard, 1);
        statsGrid.Children.Add(opensCard);

        if (row.HasLimit)
        {
            var limitCard = MakeStatCard("Daily limit", row.LimitText, row.LimitBrush);
            Grid.SetColumn(limitCard, 2);
            statsGrid.Children.Add(limitCard);
        }

        root.Children.Add(statsGrid);

        // ── Top window titles card ──
        if (rememberTitles)
        {
            root.Children.Add(MakeSectionLabel("TOP WINDOW TITLES"));

            var titlesInner = new StackPanel { Spacing = 0 };
            if (titles.Count == 0)
            {
                titlesInner.Children.Add(new TextBlock
                {
                    Text = "No window titles recorded for this range yet.",
                    FontSize = 12,
                    Foreground = UsagePalette.SecondaryText,
                    Margin = new Thickness(0, 10, 0, 10)
                });
            }
            else
            {
                long maxTitleSec = Math.Max(1, titles.Max(t => t.Seconds));
                for (int i = 0; i < titles.Count; i++)
                {
                    if (i > 0)
                    {
                        titlesInner.Children.Add(new Border
                        {
                            Height = 1,
                            Background = dividerBrush,
                            Opacity = 0.7
                        });
                    }

                    var entry = titles[i];
                    var itemStack = new StackPanel
                    {
                        Spacing = 4,
                        Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
                        Padding = new Thickness(0, 8, 0, 8)
                    };
                    string titleOpenLabel = entry.Opens == 1 ? "1 open" : $"{entry.Opens} opens";
                    string titleTip = entry.Opens > 0
                        ? $"{entry.Title}\n{UsageFormat.Duration(entry.Seconds)} · {titleOpenLabel}"
                        : $"{entry.Title}\n{UsageFormat.Duration(entry.Seconds)}";
                    ToolTipService.SetToolTip(itemStack, titleTip);

                    var topRow = new Grid { ColumnSpacing = 12 };
                    topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var titleTb = new TextBlock
                    {
                        Text = CleanWindowTitleForDisplay(entry.Title),
                        FontSize = 12.5,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    Grid.SetColumn(titleTb, 0);

                    var durTb = new TextBlock
                    {
                        Text = UsageFormat.Duration(entry.Seconds),
                        FontSize = 11.5,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        Foreground = UsagePalette.SecondaryText,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    Grid.SetColumn(durTb, 1);

                    topRow.Children.Add(titleTb);
                    topRow.Children.Add(durTb);
                    itemStack.Children.Add(topRow);

                    var bar = new ProgressBar
                    {
                        Minimum = 0,
                        Maximum = maxTitleSec,
                        Value = entry.Seconds,
                        Height = 3,
                        CornerRadius = new CornerRadius(1.5),
                        Foreground = accentBrush
                    };
                    itemStack.Children.Add(bar);

                    titlesInner.Children.Add(itemStack);
                }
            }

            root.Children.Add(new Border
            {
                Background = cardBg,
                BorderBrush = cardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 2, 14, 2),
                Child = titlesInner
            });
        }

        // ── Last 7 days card ──
        root.Children.Add(MakeSectionLabel("LAST 7 DAYS"));

        var weekInner = new StackPanel { Spacing = 8, Padding = new Thickness(14, 12, 14, 12) };
        long maxDaySec = Math.Max(1, week.Count > 0 ? week.Max(d => d.Seconds) : 1);
        foreach (var day in week)
        {
            bool isToday = day.Day == today;
            var dayRow = new Grid
            {
                ColumnSpacing = 12,
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Padding = new Thickness(4, 2, 4, 2)
            };
            dayRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82) });
            dayRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            dayRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });

            string openLabel = day.Opens == 1 ? "1 open" : $"{day.Opens} opens";
            string dayTip = day.Seconds > 0 || day.Opens > 0
                ? $"{(isToday ? "Today" : day.Day.ToString("ddd, d MMM"))} · {UsageFormat.Duration(day.Seconds)} · {openLabel}"
                : $"{(isToday ? "Today" : day.Day.ToString("ddd, d MMM"))} · No activity";
            ToolTipService.SetToolTip(dayRow, dayTip);

            var dayTb = new TextBlock
            {
                Text = isToday ? "Today" : day.Day.ToString("ddd d MMM"),
                FontSize = 12,
                FontWeight = isToday ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                Foreground = isToday ? primaryTextBrush : UsagePalette.SecondaryText,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(dayTb, 0);

            var dayBar = new ProgressBar
            {
                Minimum = 0,
                Maximum = maxDaySec,
                Value = day.Seconds,
                Height = 6,
                CornerRadius = new CornerRadius(3),
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = isToday ? accentBrush : UsagePalette.SecondaryText,
                Opacity = day.Seconds > 0 ? (isToday ? 1.0 : 0.65) : 0.2
            };
            Grid.SetColumn(dayBar, 1);

            var valTb = new TextBlock
            {
                Text = day.Seconds > 0 ? UsageFormat.Duration(day.Seconds) : "—",
                FontSize = 12,
                FontWeight = isToday ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                Foreground = day.Seconds > 0 ? primaryTextBrush : UsagePalette.SecondaryText,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(valTb, 2);

            dayRow.Children.Add(dayTb);
            dayRow.Children.Add(dayBar);
            dayRow.Children.Add(valTb);
            weekInner.Children.Add(dayRow);
        }

        root.Children.Add(new Border
        {
            Background = cardBg,
            BorderBrush = cardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = weekInner
        });

        var dialog = new ContentDialog
        {
            Title = row.DisplayName,
            Content = new ScrollViewer
            {
                Content = root,
                MaxHeight = 500,
                Padding = new Thickness(0, 0, 8, 0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            },
            PrimaryButtonText = row.HasLimit ? "Edit limit" : "Set limit…",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
            RequestedTheme = ServiceContainer.CurrentTheme
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await ShowLimitDialogAsync(row);
    }

    private async Task ShowLimitDialogAsync(AppUsageRowViewModel row)
    {
        int? current = row.HasLimit ? row.LimitMinutes : null;

        var numberBox = new NumberBox
        {
            Header = "Minutes per day",
            Minimum = 1,
            Maximum = 1440,
            Value = current ?? 30,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        var presets = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (int minutes in new[] { 15, 30, 60, 120, 180 })
        {
            var preset = new Button
            {
                Content = minutes < 60 ? $"{minutes} m" : $"{minutes / 60} h",
                Padding = new Thickness(10, 4, 10, 4),
                MinWidth = 0
            };
            preset.Click += (_, _) => numberBox.Value = minutes;
            presets.Children.Add(preset);
        }

        var panel = new StackPanel { Spacing = 12, MinWidth = 380 };
        panel.Children.Add(presets);
        panel.Children.Add(numberBox);
        panel.Children.Add(new TextBlock
        {
            Text = $"When the limit is reached, {row.DisplayName} is locked until you enter the AppLock password. " +
                   "Only time in front, while you are active, is counted.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Foreground = UsagePalette.SecondaryText
        });

        var more = new HyperlinkButton
        {
            Content = "More options (schedule, idle relock)…",
            Padding = new Thickness(0),
            Visibility = row.Rule != null ? Visibility.Visible : Visibility.Collapsed
        };

        var dialog = new ContentDialog
        {
            Title = $"Daily limit for {row.DisplayName}",
            Content = panel,
            PrimaryButtonText = "Save limit",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
            RequestedTheme = ServiceContainer.CurrentTheme
        };

        more.Click += async (_, _) =>
        {
            dialog.Hide();
            if (row.Rule == null) return;

            await new SelfDisciplineDialog(row.Rule)
            {
                XamlRoot = XamlRoot,
                RequestedTheme = ServiceContainer.CurrentTheme
            }.ShowAsync();
            RefreshView();
        };
        panel.Children.Add(more);

        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;

        if (double.IsNaN(numberBox.Value) || numberBox.Value < 1 || numberBox.Value > 1440)
        {
            await ShowMessageAsync("Invalid limit", "The daily limit must be between 1 and 1440 minutes.");
            return;
        }

        int minutesValue = (int)numberBox.Value;
        var rule = row.Rule ?? CreateRuleFor(row, LockRuleMode.LimitOnly);

        if (LimitPolicy.RequiresAuth(current, minutesValue))
        {
            if (LimitPolicy.IsBlockedDuringSchedule(rule, DateTime.Now))
            {
                await ShowMessageAsync("Limit is active",
                    "This app is inside a scheduled lock period, so its limit cannot be weakened right now.");
                return;
            }

            if (IsLimitReached(rule))
            {
                await ShowMessageAsync("App is locked",
                    "This app is currently locked by its daily limit. Unlock it before raising or removing the limit.");
                return;
            }

            if (!await EnsureAuthAsync("Confirm raising the daily limit"))
                return;
        }

        bool wasEnabled = rule.SelfDiscipline.QuotaEnabled;
        rule.SelfDiscipline.QuotaEnabled = true;
        rule.SelfDiscipline.DailyLimitMinutes = minutesValue;

        if (!wasEnabled)
        {
            rule.SelfDiscipline.QuotaDate = DateOnly.FromDateTime(DateTime.Now);
            rule.SelfDiscipline.UsedSecondsToday = 0;
            rule.SelfDiscipline.ExtraSecondsGrantedToday = 0;
        }

        SaveRule(rule);
        ServiceContainer.NotificationService.ShowSuccess(
            row.DisplayName,
            $"Daily limit set to {UsageFormat.Duration(minutesValue * 60L)}. It locks when the limit is reached.");
        RefreshView();
    }

    private async Task RemoveLimitAsync(AppUsageRowViewModel row)
    {
        var rule = row.Rule;
        if (rule == null || !rule.SelfDiscipline.QuotaEnabled) return;

        if (LimitPolicy.IsBlockedDuringSchedule(rule, DateTime.Now))
        {
            await ShowMessageAsync("Limit is active",
                "This app is inside a scheduled lock period, so its limit cannot be removed right now.");
            return;
        }

        if (IsLimitReached(rule))
        {
            await ShowMessageAsync("App is locked",
                "This app is currently locked by its daily limit. Unlock it before removing the limit.");
            return;
        }

        if (!await EnsureAuthAsync("Confirm removing the daily limit"))
            return;

        rule.SelfDiscipline.QuotaEnabled = false;

        if (LimitPolicy.ShouldDeleteRuleOnRemoveLimit(rule))
        {
            ServiceContainer.LockManager.RemoveRule(rule.Id);
            ServiceContainer.NotificationService.ShowSuccess(row.DisplayName, "Daily limit removed; the limit-only rule was deleted.");
        }
        else
        {
            SaveRule(rule);
            ServiceContainer.NotificationService.ShowSuccess(row.DisplayName, "Daily limit removed.");
        }

        RefreshView();
    }

    private void LockThisApp(AppUsageRowViewModel row)
    {
        var rule = row.Rule ?? CreateRuleFor(row, LockRuleMode.AlwaysLocked);
        rule.Mode = LockRuleMode.AlwaysLocked;
        SaveRule(rule);
        ServiceContainer.NotificationService.ShowSuccess(
            row.DisplayName,
            "This app is now in Protected Applications and locks when opened.");
        RefreshView();
    }

    private void ToggleHide(AppUsageRowViewModel row)
    {
        var settings = ViewModel.Settings;
        var hidden = settings.HiddenAppKeys;

        if (row.IsHidden)
            hidden.RemoveAll(k => string.Equals(k, row.AppKey, StringComparison.OrdinalIgnoreCase));
        else if (!hidden.Any(k => string.Equals(k, row.AppKey, StringComparison.OrdinalIgnoreCase)))
            hidden.Add(row.AppKey);

        ServiceContainer.ScreenTimeService.Save();
        RefreshView();
    }

    private async void MostUsedInfoButton_Click(object sender, RoutedEventArgs e)
    {
        var range = new UsageRange(ViewModel.RangeKind, ViewModel.AnchorDate);
        var settings = ViewModel.Settings;
        var titles = ServiceContainer.ScreenTimeService.Store
            .GetTopWindowTitlesAllApps(range.From, range.To, settings.ExcludedAppKeys, limit: 25);

        var cardBg = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"];
        var cardBorder = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"];
        var subtleBg = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"];
        var accentBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];

        var root = new StackPanel { Spacing = 10, MinWidth = 460, MaxWidth = 540 };
        root.Children.Add(new TextBlock
        {
            Text = $"Top window titles across all apps · {range.Title}",
            FontSize = 12.5,
            Foreground = UsagePalette.SecondaryText,
            TextWrapping = TextWrapping.Wrap
        });

        if (!settings.RememberWindowTitles)
        {
            root.Children.Add(new InfoBar
            {
                Severity = InfoBarSeverity.Informational,
                IsOpen = true,
                IsClosable = false,
                Title = "Window title recording is off",
                Message = "Enable 'Remember window titles' in Screen Time settings to collect new titles."
            });
        }

        if (titles.Count == 0)
        {
            root.Children.Add(new Border
            {
                Background = cardBg,
                BorderBrush = cardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(16, 20, 16, 20),
                Child = new TextBlock
                {
                    Text = "No window titles recorded for this period yet.",
                    FontSize = 13,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Foreground = UsagePalette.SecondaryText
                }
            });
        }
        else
        {
            long maxSeconds = Math.Max(1, titles[0].Seconds);
            var listStack = new StackPanel { Spacing = 6 };

            foreach (var t in titles)
            {
                string cleanTitle = CleanWindowTitleForDisplay(t.Title);
                var rowStack = new StackPanel { Spacing = 5 };

                var topLine = new Grid { ColumnSpacing = 10 };
                topLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                topLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var titleText = new TextBlock
                {
                    Text = cleanTitle,
                    FontSize = 13,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                ToolTipService.SetToolTip(titleText, t.Title);
                Grid.SetColumn(titleText, 0);
                topLine.Children.Add(titleText);

                var statsText = new TextBlock
                {
                    Text = UsageFormat.Duration(t.Seconds),
                    FontSize = 12,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = UsagePalette.SecondaryText,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(statsText, 1);
                topLine.Children.Add(statsText);

                var metaLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                metaLine.Children.Add(new Border
                {
                    Background = subtleBg,
                    BorderBrush = cardBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(6, 1, 6, 1),
                    Child = new TextBlock
                    {
                        Text = t.DisplayName,
                        FontSize = 11,
                        Foreground = UsagePalette.SecondaryText
                    }
                });
                metaLine.Children.Add(new TextBlock
                {
                    Text = $"{t.Opens} {(t.Opens == 1 ? "open" : "opens")}",
                    FontSize = 11,
                    Foreground = UsagePalette.SecondaryText,
                    VerticalAlignment = VerticalAlignment.Center
                });

                var barTrack = new Grid
                {
                    Height = 3,
                    Margin = new Thickness(0, 2, 0, 0)
                };
                barTrack.Children.Add(new Border
                {
                    Background = subtleBg,
                    CornerRadius = new CornerRadius(2)
                });
                var barFill = new ProgressBar
                {
                    Minimum = 0,
                    Maximum = maxSeconds,
                    Value = t.Seconds,
                    Height = 3,
                    Foreground = accentBrush,
                    Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent)
                };
                barTrack.Children.Add(barFill);

                rowStack.Children.Add(topLine);
                rowStack.Children.Add(metaLine);
                rowStack.Children.Add(barTrack);

                listStack.Children.Add(new Border
                {
                    Background = cardBg,
                    BorderBrush = cardBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(12, 9, 12, 9),
                    Child = rowStack
                });
            }

            root.Children.Add(new ScrollViewer
            {
                Content = listStack,
                MaxHeight = 420,
                Padding = new Thickness(0, 0, 10, 0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            });
        }

        var dlg = new ContentDialog
        {
            Title = "Top window titles",
            Content = root,
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
            RequestedTheme = ServiceContainer.CurrentTheme
        };
        await dlg.ShowAsync();
    }

    private void ExcludeFromTracking(AppUsageRowViewModel row)
    {
        if (!row.CanExclude)
        {
            ServiceContainer.NotificationService.ShowWarning(row.DisplayName, "Remove the daily limit before excluding this app.");
            return;
        }

        var settings = ViewModel.Settings;
        if (!settings.ExcludedAppKeys.Any(k => string.Equals(k, row.AppKey, StringComparison.OrdinalIgnoreCase)))
            settings.ExcludedAppKeys.Add(row.AppKey);

        ServiceContainer.ScreenTimeService.Save();
        ServiceContainer.NotificationService.ShowInfo(row.DisplayName, "Screen Time no longer records this app.");
        RefreshView();
    }

    private LockRule CreateRuleFor(AppUsageRowViewModel row, LockRuleMode mode)
    {
        string processName = !string.IsNullOrEmpty(row.ExePath)
            ? Path.GetFileNameWithoutExtension(row.ExePath)
            : row.DisplayName;

        var rule = new LockRule
        {
            Type = LockRuleType.ProcessName,
            Mode = mode,
            ProcessName = processName,
            ProcessPath = row.ExePath ?? string.Empty,
            DisplayName = row.DisplayName,
            AppKey = row.AppKey
        };
        rule.SelfDiscipline.QuotaDate = DateOnly.FromDateTime(DateTime.Now);

        ServiceContainer.LockManager.AddRule(rule);
        return rule;
    }

    private static bool IsLimitReached(LockRule rule)
    {
        var sd = rule.SelfDiscipline;
        if (!sd.QuotaEnabled) return false;
        if (sd.QuotaDate != DateOnly.FromDateTime(DateTime.Now)) return false;

        int limit = Math.Max(1, sd.DailyLimitMinutes) * 60 + Math.Max(0, sd.ExtraSecondsGrantedToday);
        return sd.UsedSecondsToday >= limit;
    }

    private static void SaveRule(LockRule rule)
    {
        ServiceContainer.SettingsStore.Save(ServiceContainer.Settings);
        rule.NotifySelfDisciplineChanged();
    }

    // ── Maintenance ───────────────────────────────────────────────────────────

    private void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var range = new UsageRange(ViewModel.RangeKind, ViewModel.AnchorDate);
            string suggested = $"screen-time-{range.From:yyyy-MM-dd}-to-{range.To:yyyy-MM-dd}.csv";

            string? path = NativeFileDialog.Save(
                "Export screen time",
                "CSV files (*.csv)\0*.csv\0All files (*.*)\0*.*\0",
                "csv",
                suggested);

            if (string.IsNullOrEmpty(path)) return;

            var hidden = ViewModel.Settings.HiddenAppKeys;
            string csv = ServiceContainer.ScreenTimeService.Store.ExportCsv(
                range.From, range.To, ViewModel.ShowHidden ? null : hidden);

            File.WriteAllText(path, csv);
            ServiceContainer.NotificationService.ShowSuccess("Screen time exported", path);
        }
        catch (Exception ex)
        {
            ServiceContainer.NotificationService.ShowError("Export failed", ex.Message);
        }
    }

    private async void ClearData_Click(object sender, RoutedEventArgs e)
    {
        var confirm = new ContentDialog
        {
            Title = "Clear all screen time data?",
            Content = new TextBlock
            {
                Text = "This deletes the recorded history on this PC. It does not reset today's limits or any quota; those stay in the protected settings.",
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 420
            },
            PrimaryButtonText = "Clear data",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
            RequestedTheme = ServiceContainer.CurrentTheme
        };

        if (await confirm.ShowAsync() != ContentDialogResult.Primary)
            return;

        if (!await EnsureAuthAsync("Confirm clearing screen time data"))
            return;

        ServiceContainer.ScreenTimeService.Store.ClearAll();
        RefreshView();
        ServiceContainer.NotificationService.ShowSuccess("Screen time", "History cleared. Today's limits were not changed.");
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private async Task<bool> EnsureAuthAsync(string reason)
    {
        try
        {
            var dialog = new AuthDialog(ServiceContainer.AuthService)
            {
                XamlRoot = XamlRoot,
                RequestedTheme = ServiceContainer.CurrentTheme,
                Context = AppLock.Models.AuthContext.General
            };
            await dialog.ShowAsync();
            return dialog.IsAuthenticated;
        }
        catch (Exception ex)
        {
            ServiceContainer.NotificationService.ShowError("Verification failed", ex.Message);
            return false;
        }
    }

    private async Task ShowMessageAsync(string title, string message)
    {
        await new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 },
            CloseButtonText = "OK",
            XamlRoot = XamlRoot,
            RequestedTheme = ServiceContainer.CurrentTheme
        }.ShowAsync();
    }
}
