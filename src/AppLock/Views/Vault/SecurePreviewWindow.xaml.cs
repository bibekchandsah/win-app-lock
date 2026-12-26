using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Storage.Streams;
using Windows.System;
using AppLock.Models.Vault;
using AppLock.Services;
using AppLock.Services.Vault;
using WinRT.Interop;

namespace AppLock.Views.Vault;

public sealed partial class SecurePreviewWindow : Window
{
    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(nint hWnd, uint dwAffinity);

    [DllImport("user32.dll")]
    private static extern nint SendMessage(nint hWnd, uint msg, nint wParam, nint lParam);

    private const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;
    private const uint WM_SETICON = 0x0080;

    private readonly VaultSession _session;
    private readonly IndexItem _item;
    private readonly nint _hwnd;
    private System.Drawing.Icon? _windowIcon;

    private static readonly object OpenWindowsLock = new();
    private static readonly List<SecurePreviewWindow> OpenWindows = new();

    private InMemoryRandomAccessStream? _memoryStream;
    private PdfDocument? _pdfDoc;
    private double _currentZoom = 1.0;
    private double _currentAngle = 0.0;
    private string _originalText = string.Empty;
    private readonly List<int> _searchMatches = new();
    private int _currentMatchIndex = -1;
    private readonly List<string[]> _csvRows = new();
    private string[] _csvHeaders = Array.Empty<string>();
    private string _csvRawText = string.Empty;
    private const int MaxCsvPreviewRows = 500;

    public SecurePreviewWindow(VaultSession session, IndexItem item)
    {
        _session = session;
        _item = item;
        InitializeComponent();

        _hwnd = WindowNative.GetWindowHandle(this);
        Title = $"{item.Name} — Secure Preview";
        FileNameText.Text = item.Name;

        // Apply screen capture protection (per-vault override takes precedence over global setting)
        var reg = ServiceContainer.Settings.Vault.Vaults.Find(v => v.Id == _session.VaultId);
        bool blockCapture = reg?.ExcludeFromCapture
                            ?? ServiceContainer.Settings.Vault.ExcludeFromCapture;
        if (blockCapture)
        {
            SetWindowDisplayAffinity(_hwnd, WDA_EXCLUDEFROMCAPTURE);
        }

        // Set default window size
        var appWindow = AppWindow;
        appWindow.Resize(new Windows.Graphics.SizeInt32(960, 680));

        SetAppIcon();

        // Apply Mica backdrop (same as MainWindow) so the preview window
        // blends with the system wallpaper instead of using a flat grey surface.
        if (MicaController.IsSupported())
        {
            SystemBackdrop = new MicaBackdrop { Kind = MicaKind.Base };
        }

        // Sync theme with the current app theme so controls look correct
        // in both Light and Dark mode regardless of which window launched us.
        if (Content is FrameworkElement root)
        {
            root.RequestedTheme = ServiceContainer.CurrentTheme;
        }

        // Close immediately when vault locks
        ServiceContainer.VaultSessionManager.VaultLocked += OnVaultLocked;
        this.Closed += OnWindowClosed;

        lock (OpenWindowsLock)
        {
            OpenWindows.Add(this);
        }

        _ = LoadContentAsync();
    }

    public static void CloseAllOpenWindows()
    {
        List<SecurePreviewWindow> snapshot;
        lock (OpenWindowsLock)
        {
            snapshot = new List<SecurePreviewWindow>(OpenWindows);
            OpenWindows.Clear();
        }

        foreach (var win in snapshot)
        {
            try { win.Close(); } catch { }
        }
    }

    private void SetAppIcon()
    {
        try
        {
            var iconPath = Path.Combine(AppContext.BaseDirectory, "icons", "icon.ico");
            if (File.Exists(iconPath))
            {
                AppWindow?.SetIcon(iconPath);
                _windowIcon = new System.Drawing.Icon(iconPath);
                var hIcon = _windowIcon.Handle;
                if (hIcon != IntPtr.Zero)
                {
                    SendMessage(_hwnd, WM_SETICON, (nint)1, hIcon); // ICON_BIG
                    SendMessage(_hwnd, WM_SETICON, (nint)0, hIcon); // ICON_SMALL
                }
            }
        }
        catch { }
    }

    private void OnVaultLocked(object? sender, Guid vaultId)
    {
        if (vaultId == _session.VaultId)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                Close();
            });
        }
    }

    private void OnWindowClosed(object sender, Microsoft.UI.Xaml.WindowEventArgs args)
    {
        ServiceContainer.VaultSessionManager.VaultLocked -= OnVaultLocked;
        lock (OpenWindowsLock)
        {
            OpenWindows.Remove(this);
        }

        _memoryStream?.Dispose();
        _memoryStream = null;
        _pdfDoc = null;
        _windowIcon?.Dispose();
        _windowIcon = null;
    }

    private async Task LoadContentAsync()
    {
        LoadingRing.IsActive = true;
        ErrorPanel.Visibility = Visibility.Collapsed;

        var category = PreviewService.GetCategory(_item.Name);

        try
        {
            switch (category)
            {
                case PreviewCategory.Image:
                    await LoadImagePreviewAsync();
                    break;
                case PreviewCategory.Text:
                    await LoadTextPreviewAsync();
                    break;
                case PreviewCategory.Markdown:
                    await LoadMarkdownPreviewAsync();
                    break;
                case PreviewCategory.Csv:
                    await LoadCsvPreviewAsync();
                    break;
                case PreviewCategory.Pdf:
                    await LoadPdfPreviewAsync();
                    break;
                case PreviewCategory.Media:
                    await LoadMediaPreviewAsync();
                    break;
                default:
                    ShowFileDetails();
                    break;
            }
        }
        catch (Exception ex)
        {
            LogService.LogAction("Vault", $"Preview failed for '{_item.Name}': {ex.Message}");
            ShowError($"Failed to decrypt and preview: {ex.Message}");
        }
        finally
        {
            LoadingRing.IsActive = false;
        }
    }

    // ---- Image Preview ------------------------------------------------

    private async Task LoadImagePreviewAsync()
    {
        ImageControlsPanel.Visibility = Visibility.Visible;
        ImageScrollViewer.Visibility = Visibility.Visible;

        _memoryStream = await PreviewService.LoadToMemoryStreamAsync(_session, _item);

        var bitmap = new BitmapImage();
        await bitmap.SetSourceAsync(_memoryStream);
        PreviewImage.Source = bitmap;
        UpdateImageLayoutBounds();
    }

    private void UpdateImageLayoutBounds()
    {
        if (PreviewImage.Source is not BitmapImage bmp || bmp.PixelWidth <= 0 || bmp.PixelHeight <= 0)
            return;

        double viewportW = Math.Max(300, ImageScrollViewer.ActualWidth - 48);
        double viewportH = Math.Max(200, ImageScrollViewer.ActualHeight - 48);
        bool swapped = Math.Abs((_currentAngle % 180) - 90) < 0.01;

        double baseW = bmp.PixelWidth;
        double baseH = bmp.PixelHeight;
        double fitScale = Math.Min(1.0, Math.Min(
            viewportW / (swapped ? baseH : baseW),
            viewportH / (swapped ? baseW : baseH)));

        double displayW = baseW * fitScale;
        double displayH = baseH * fitScale;

        PreviewImage.Width = displayW;
        PreviewImage.Height = displayH;
        ImageRotate.Angle = _currentAngle;

        ImageHostGrid.MinWidth = (swapped ? displayH : displayW) + 48;
        ImageHostGrid.MinHeight = (swapped ? displayW : displayH) + 48;
    }

    private void ApplyImageZoom(float zoom)
    {
        float clamped = Math.Clamp(zoom, 0.2f, 5.0f);
        _currentZoom = clamped;
        ImageScrollViewer.ChangeView(null, null, clamped, disableAnimation: false);
        ImageZoomText.Text = $"{Math.Round(clamped * 100)}%";
    }

    private void ZoomInButton_Click(object sender, RoutedEventArgs e)
    {
        ApplyImageZoom(ImageScrollViewer.ZoomFactor * 1.25f);
    }

    private void ZoomOutButton_Click(object sender, RoutedEventArgs e)
    {
        ApplyImageZoom(ImageScrollViewer.ZoomFactor / 1.25f);
    }

    private void RotateButton_Click(object sender, RoutedEventArgs e)
    {
        _currentAngle = (_currentAngle + 90) % 360;
        UpdateImageLayoutBounds();
    }

    private void ResetZoomButton_Click(object sender, RoutedEventArgs e)
    {
        _currentAngle = 0.0;
        UpdateImageLayoutBounds();
        ApplyImageZoom(1.0f);
    }

    private void ImageScrollViewer_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
    {
        _currentZoom = ImageScrollViewer.ZoomFactor;
        ImageZoomText.Text = $"{Math.Round(_currentZoom * 100)}%";
    }

    private void ImageScrollViewer_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        float target = Math.Abs(ImageScrollViewer.ZoomFactor - 1.0f) < 0.05f ? 2.0f : 1.0f;
        ApplyImageZoom(target);
        e.Handled = true;
    }

    // ---- Text Preview -------------------------------------------------

    private async Task LoadTextPreviewAsync()
    {
        TextControlsPanel.Visibility = Visibility.Visible;
        TextScrollViewer.Visibility = Visibility.Visible;

        var (text, truncated) = await PreviewService.ReadTextAsync(_session, _item);
        _originalText = text;
        PreviewTextBlock.Text = text;

        if (truncated)
        {
            WarningInfoBar.Message = "This file is larger than 4 MB. Showing the first 4 MB.";
            WarningInfoBar.IsOpen = true;
        }
    }

    private void ApplyWordWrapState(bool wrap)
    {
        PreviewTextBlock.TextWrapping = wrap
            ? Microsoft.UI.Xaml.TextWrapping.Wrap
            : Microsoft.UI.Xaml.TextWrapping.NoWrap;
        TextScrollViewer.HorizontalScrollBarVisibility = wrap
            ? ScrollBarVisibility.Disabled
            : ScrollBarVisibility.Auto;
    }

    private void WordWrapToggle_Click(object sender, RoutedEventArgs e)
    {
        ApplyWordWrapState(WordWrapToggle.IsChecked == true);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _searchMatches.Clear();
        _currentMatchIndex = -1;
        PreviewTextBlock.TextHighlighters.Clear();

        var q = SearchBox.Text;
        if (string.IsNullOrEmpty(q) || string.IsNullOrEmpty(_originalText))
        {
            SearchCountText.Visibility = Visibility.Collapsed;
            FindPrevButton.IsEnabled = false;
            FindNextButton.IsEnabled = false;
            return;
        }

        int pos = 0;
        while ((pos = _originalText.IndexOf(q, pos, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            _searchMatches.Add(pos);
            pos += Math.Max(1, q.Length);
        }

        SearchCountText.Visibility = Visibility.Visible;
        if (_searchMatches.Count == 0)
        {
            SearchCountText.Text = "0/0";
            FindPrevButton.IsEnabled = false;
            FindNextButton.IsEnabled = false;
            return;
        }

        // Highlight all occurrences so matches stay visible while SearchBox keeps focus.
        var allHighlighter = new TextHighlighter
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(110, 245, 196, 66)),
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.Black)
        };
        foreach (var start in _searchMatches)
        {
            allHighlighter.Ranges.Add(new TextRange { StartIndex = start, Length = q.Length });
        }
        PreviewTextBlock.TextHighlighters.Add(allHighlighter);

        FindPrevButton.IsEnabled = _searchMatches.Count > 1;
        FindNextButton.IsEnabled = _searchMatches.Count > 1;

        _currentMatchIndex = 0;
        FocusMatch(_currentMatchIndex, q.Length);
    }

    private void FocusMatch(int matchIdx, int length)
    {
        if (matchIdx < 0 || matchIdx >= _searchMatches.Count) return;

        // Replace active highlighter (keep index 0 as all-matches highlighter)
        while (PreviewTextBlock.TextHighlighters.Count > 1)
            PreviewTextBlock.TextHighlighters.RemoveAt(1);

        int start = _searchMatches[matchIdx];
        var activeHighlighter = new TextHighlighter
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(220, 255, 140, 0)),
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.Black)
        };
        activeHighlighter.Ranges.Add(new TextRange { StartIndex = start, Length = length });
        PreviewTextBlock.TextHighlighters.Add(activeHighlighter);

        SearchCountText.Text = $"{matchIdx + 1}/{_searchMatches.Count}";

        // Estimate vertical scroll position based on line number
        int lineNumber = 0;
        for (int i = 0; i < start && i < _originalText.Length; i++)
        {
            if (_originalText[i] == '\n') lineNumber++;
        }
        double targetOffset = Math.Max(0, lineNumber * 20.0 - (TextScrollViewer.ViewportHeight / 3.0));
        TextScrollViewer.ChangeView(null, targetOffset, null, disableAnimation: false);
    }

    private void FindPrevButton_Click(object sender, RoutedEventArgs e)
    {
        if (_searchMatches.Count == 0 || string.IsNullOrEmpty(SearchBox.Text)) return;
        _currentMatchIndex = (_currentMatchIndex - 1 + _searchMatches.Count) % _searchMatches.Count;
        FocusMatch(_currentMatchIndex, SearchBox.Text.Length);
    }

    private void FindNextButton_Click(object sender, RoutedEventArgs e)
    {
        if (_searchMatches.Count == 0 || string.IsNullOrEmpty(SearchBox.Text)) return;
        _currentMatchIndex = (_currentMatchIndex + 1) % _searchMatches.Count;
        FocusMatch(_currentMatchIndex, SearchBox.Text.Length);
    }

    private void SearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter || _searchMatches.Count == 0 || string.IsNullOrEmpty(SearchBox.Text))
            return;

        var shiftState = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift);
        bool isShift = shiftState.HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (isShift)
            FindPrevButton_Click(sender, e);
        else
            FindNextButton_Click(sender, e);
        e.Handled = true;
    }

    // ---- Markdown Preview ---------------------------------------------

    private async Task LoadMarkdownPreviewAsync()
    {
        MdControlsPanel.Visibility = Visibility.Visible;
        MdScrollViewer.Visibility = Visibility.Visible;

        var (text, truncated) = await PreviewService.ReadTextAsync(_session, _item);
        _originalText = text;
        PreviewTextBlock.Text = text;

        if (truncated)
        {
            WarningInfoBar.Message = "This Markdown file is larger than 4 MB. Showing the first 4 MB.";
            WarningInfoBar.IsOpen = true;
        }

        RenderMarkdown(text);
    }

    private void MdRawToggle_Click(object sender, RoutedEventArgs e)
    {
        bool raw = MdRawToggle.IsChecked == true;
        MdScrollViewer.Visibility = raw ? Visibility.Collapsed : Visibility.Visible;
        TextScrollViewer.Visibility = raw ? Visibility.Visible : Visibility.Collapsed;
        TextControlsPanel.Visibility = raw ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RenderMarkdown(string markdown)
    {
        MdContentPanel.Children.Clear();

        var primaryBrush = Application.Current.Resources.TryGetValue("TextFillColorPrimaryBrush", out var pb) && pb is Brush b1 ? b1 : null;
        var secondaryBrush = Application.Current.Resources.TryGetValue("TextFillColorSecondaryBrush", out var sb) && sb is Brush b2 ? b2 : null;
        var accentBrush = Application.Current.Resources.TryGetValue("AccentFillColorDefaultBrush", out var ab) && ab is Brush b3 ? b3 : null;
        var codeBg = Application.Current.Resources.TryGetValue("SubtleFillColorSecondaryBrush", out var cb) && cb is Brush b4
            ? b4 : new SolidColorBrush(Windows.UI.Color.FromArgb(40, 128, 128, 128));
        var borderBrush = Application.Current.Resources.TryGetValue("DividerStrokeColorDefaultBrush", out var db) && db is Brush b5
            ? b5 : new SolidColorBrush(Windows.UI.Color.FromArgb(80, 128, 128, 128));

        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        bool inCodeBlock = false;
        var codeBuffer = new System.Text.StringBuilder();

        void FlushCodeBlock()
        {
            var codeText = codeBuffer.ToString().TrimEnd('\n');
            codeBuffer.Clear();
            MdContentPanel.Children.Add(new Border
            {
                Background = codeBg,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 10, 12, 10),
                Child = new TextBlock
                {
                    Text = codeText,
                    FontFamily = new FontFamily("Cascadia Code, Consolas, Courier New"),
                    FontSize = 12.5,
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true,
                    Foreground = primaryBrush
                }
            });
        }

        void AddInlineRuns(InlineCollection inlines, string text)
        {
            int i = 0;
            var plain = new System.Text.StringBuilder();
            void FlushPlain()
            {
                if (plain.Length > 0)
                {
                    inlines.Add(new Run { Text = plain.ToString() });
                    plain.Clear();
                }
            }

            while (i < text.Length)
            {
                // Bold **text**
                if (i + 1 < text.Length && text[i] == '*' && text[i + 1] == '*')
                {
                    int end = text.IndexOf("**", i + 2, StringComparison.Ordinal);
                    if (end > i + 2)
                    {
                        FlushPlain();
                        inlines.Add(new Bold
                        {
                            Inlines = { new Run { Text = text.Substring(i + 2, end - (i + 2)) } }
                        });
                        i = end + 2;
                        continue;
                    }
                }
                // Inline code `text`
                if (text[i] == '`')
                {
                    int end = text.IndexOf('`', i + 1);
                    if (end > i + 1)
                    {
                        FlushPlain();
                        inlines.Add(new Run
                        {
                            Text = text.Substring(i + 1, end - (i + 1)),
                            FontFamily = new FontFamily("Cascadia Code, Consolas, Courier New"),
                            Foreground = accentBrush ?? primaryBrush
                        });
                        i = end + 1;
                        continue;
                    }
                }
                // Link [label](url)
                if (text[i] == '[')
                {
                    int closeBracket = text.IndexOf("](", i + 1, StringComparison.Ordinal);
                    if (closeBracket > i + 1)
                    {
                        int closeParen = text.IndexOf(')', closeBracket + 2);
                        if (closeParen > closeBracket + 2)
                        {
                            FlushPlain();
                            string label = text.Substring(i + 1, closeBracket - (i + 1));
                            string url = text.Substring(closeBracket + 2, closeParen - (closeBracket + 2));
                            var run = new Run { Text = label, Foreground = accentBrush ?? primaryBrush };
                            if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
                            {
                                var link = new Hyperlink { NavigateUri = uri };
                                link.Inlines.Add(run);
                                inlines.Add(link);
                            }
                            else
                            {
                                inlines.Add(run);
                            }
                            i = closeParen + 1;
                            continue;
                        }
                    }
                }
                // Italic *text*
                if (text[i] == '*')
                {
                    int end = text.IndexOf('*', i + 1);
                    if (end > i + 1)
                    {
                        FlushPlain();
                        inlines.Add(new Italic
                        {
                            Inlines = { new Run { Text = text.Substring(i + 1, end - (i + 1)) } }
                        });
                        i = end + 1;
                        continue;
                    }
                }

                plain.Append(text[i]);
                i++;
            }
            FlushPlain();
        }

        foreach (var rawLine in lines)
        {
            string trimmed = rawLine.Trim();
            if (trimmed.StartsWith("```"))
            {
                if (inCodeBlock)
                {
                    FlushCodeBlock();
                    inCodeBlock = false;
                }
                else
                {
                    inCodeBlock = true;
                }
                continue;
            }

            if (inCodeBlock)
            {
                codeBuffer.AppendLine(rawLine);
                continue;
            }

            if (string.IsNullOrWhiteSpace(rawLine))
            {
                MdContentPanel.Children.Add(new Border { Height = 4 });
                continue;
            }

            // Horizontal rule
            if (trimmed is "---" or "***" or "___")
            {
                MdContentPanel.Children.Add(new Border
                {
                    Height = 1,
                    Background = borderBrush,
                    Margin = new Thickness(0, 6, 0, 6)
                });
                continue;
            }

            // Heading
            if (rawLine.StartsWith('#'))
            {
                int level = 0;
                while (level < rawLine.Length && level < 6 && rawLine[level] == '#') level++;
                if (level < rawLine.Length && rawLine[level] == ' ')
                {
                    string content = rawLine[(level + 1)..].Trim();
                    double fontSize = level switch
                    {
                        1 => 26,
                        2 => 22,
                        3 => 18,
                        4 => 16,
                        5 => 14.5,
                        _ => 13.5
                    };
                    var tb = new TextBlock
                    {
                        FontSize = fontSize,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        TextWrapping = TextWrapping.Wrap,
                        IsTextSelectionEnabled = true,
                        Foreground = primaryBrush,
                        Margin = new Thickness(0, level <= 2 ? 10 : 6, 0, 2)
                    };
                    AddInlineRuns(tb.Inlines, content);
                    MdContentPanel.Children.Add(tb);
                    continue;
                }
            }

            // Blockquote
            if (trimmed.StartsWith("> "))
            {
                var qText = new TextBlock
                {
                    FontSize = 13.5,
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true,
                    Foreground = secondaryBrush
                };
                AddInlineRuns(qText.Inlines, trimmed[2..]);
                MdContentPanel.Children.Add(new Border
                {
                    BorderBrush = accentBrush ?? borderBrush,
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    Background = codeBg,
                    Padding = new Thickness(12, 6, 12, 6),
                    CornerRadius = new CornerRadius(0, 4, 4, 0),
                    Child = qText
                });
                continue;
            }

            // Bullet list
            if (trimmed.StartsWith("- ") || trimmed.StartsWith("* "))
            {
                var grid = new Grid { ColumnSpacing = 8, Margin = new Thickness(12, 0, 0, 0) };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.Children.Add(new TextBlock { Text = "•", FontSize = 14, Foreground = accentBrush ?? primaryBrush });
                var itemTb = new TextBlock { FontSize = 13.5, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Foreground = primaryBrush };
                AddInlineRuns(itemTb.Inlines, trimmed[2..]);
                Grid.SetColumn(itemTb, 1);
                grid.Children.Add(itemTb);
                MdContentPanel.Children.Add(grid);
                continue;
            }

            // Normal paragraph
            var pTb = new TextBlock
            {
                FontSize = 13.5,
                LineHeight = 21,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
                Foreground = primaryBrush
            };
            AddInlineRuns(pTb.Inlines, rawLine);
            MdContentPanel.Children.Add(pTb);
        }

        if (inCodeBlock && codeBuffer.Length > 0)
            FlushCodeBlock();
    }

    // ---- CSV Table Preview --------------------------------------------

    private async Task LoadCsvPreviewAsync()
    {
        CsvControlsPanel.Visibility = Visibility.Visible;
        CsvScrollViewer.Visibility = Visibility.Visible;

        var (text, truncated) = await PreviewService.ReadTextAsync(_session, _item);
        _csvRawText = text;
        _originalText = text;
        PreviewTextBlock.Text = text;

        char delimiter = Path.GetExtension(_item.Name).Equals(".tsv", StringComparison.OrdinalIgnoreCase) ? '\t' : ',';
        var parsed = ParseCsv(text, delimiter);
        if (parsed.Count > 0)
        {
            _csvHeaders = parsed[0];
            _csvRows.Clear();
            for (int i = 1; i < parsed.Count; i++)
                _csvRows.Add(parsed[i]);
        }

        if (truncated)
        {
            WarningInfoBar.Message = "This CSV file is larger than 4 MB. Showing the first 4 MB.";
            WarningInfoBar.IsOpen = true;
        }
        else if (_csvRows.Count > MaxCsvPreviewRows)
        {
            WarningInfoBar.Message = $"Showing first {MaxCsvPreviewRows:N0} of {_csvRows.Count:N0} rows for fast preview. Toggle 'Raw text' or open externally to view all.";
            WarningInfoBar.IsOpen = true;
        }

        RenderCsvTable(string.Empty);
    }

    private void CsvRawToggle_Click(object sender, RoutedEventArgs e)
    {
        bool raw = CsvRawToggle.IsChecked == true;
        CsvScrollViewer.Visibility = raw ? Visibility.Collapsed : Visibility.Visible;
        TextScrollViewer.Visibility = raw ? Visibility.Visible : Visibility.Collapsed;
        TextControlsPanel.Visibility = raw ? Visibility.Visible : Visibility.Collapsed;
        CsvFilterBox.Visibility = raw ? Visibility.Collapsed : Visibility.Visible;
    }

    private void CsvFilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        RenderCsvTable(CsvFilterBox.Text.Trim());
    }

    private void RenderCsvTable(string filter)
    {
        CsvTableContainer.Children.Clear();
        int colCount = _csvHeaders.Length;
        if (colCount == 0)
        {
            CsvStatsText.Text = "0 rows";
            return;
        }

        var filtered = string.IsNullOrEmpty(filter)
            ? _csvRows
            : _csvRows.FindAll(r => Array.Exists(r, cell => cell.Contains(filter, StringComparison.OrdinalIgnoreCase)));

        int displayCount = Math.Min(filtered.Count, MaxCsvPreviewRows);
        CsvStatsText.Text = $"{filtered.Count:N0} rows · {colCount} cols";

        var headerBg = Application.Current.Resources.TryGetValue("SubtleFillColorTertiaryBrush", out var hb) && hb is Brush b1
            ? b1 : new SolidColorBrush(Windows.UI.Color.FromArgb(40, 128, 128, 128));
        var altBg = Application.Current.Resources.TryGetValue("SubtleFillColorSecondaryBrush", out var ab) && ab is Brush b2
            ? b2 : new SolidColorBrush(Windows.UI.Color.FromArgb(18, 128, 128, 128));
        var borderBrush = Application.Current.Resources.TryGetValue("DividerStrokeColorDefaultBrush", out var db) && db is Brush b3
            ? b3 : new SolidColorBrush(Windows.UI.Color.FromArgb(60, 128, 128, 128));
        var primaryFg = Application.Current.Resources.TryGetValue("TextFillColorPrimaryBrush", out var pf) && pf is Brush b4
            ? b4 : null;
        var secondaryFg = Application.Current.Resources.TryGetValue("TextFillColorSecondaryBrush", out var sf) && sf is Brush b5
            ? b5 : null;

        // Compute reasonable column widths (clamped 90..260px)
        var colWidths = new double[colCount];
        for (int c = 0; c < colCount; c++)
        {
            int maxLen = _csvHeaders[c].Length;
            int sampleRows = Math.Min(displayCount, 50);
            for (int r = 0; r < sampleRows; r++)
            {
                if (c < filtered[r].Length && filtered[r][c].Length > maxLen)
                    maxLen = filtered[r][c].Length;
            }
            colWidths[c] = Math.Clamp(maxLen * 8.2 + 24, 90, 260);
        }

        Border BuildRow(string[] cells, bool isHeader, bool isAlt, int rowNum)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
            for (int c = 0; c < colCount; c++)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(colWidths[c]) });

            var idxTb = new TextBlock
            {
                Text = isHeader ? "#" : rowNum.ToString(),
                FontSize = 11.5,
                Foreground = secondaryFg,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 6, 4, 6)
            };
            Grid.SetColumn(idxTb, 0);
            grid.Children.Add(idxTb);

            for (int c = 0; c < colCount; c++)
            {
                string val = c < cells.Length ? cells[c] : string.Empty;
                var tb = new TextBlock
                {
                    Text = val,
                    FontSize = isHeader ? 12.5 : 12,
                    FontWeight = isHeader ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                    Foreground = isHeader ? primaryFg : primaryFg,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 6, 8, 6)
                };
                if (val.Length > 28)
                    ToolTipService.SetToolTip(tb, val);
                Grid.SetColumn(tb, c + 1);
                grid.Children.Add(tb);
            }

            return new Border
            {
                Background = isHeader ? headerBg : (isAlt ? altBg : null),
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = grid
            };
        }

        CsvTableContainer.Children.Add(BuildRow(_csvHeaders, isHeader: true, isAlt: false, rowNum: 0));
        for (int r = 0; r < displayCount; r++)
        {
            CsvTableContainer.Children.Add(BuildRow(filtered[r], isHeader: false, isAlt: r % 2 == 1, rowNum: r + 1));
        }
    }

    private static List<string[]> ParseCsv(string text, char delimiter)
    {
        var rows = new List<string[]>();
        var currentRow = new List<string>();
        var field = new System.Text.StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(ch);
                }
            }
            else
            {
                if (ch == '"')
                {
                    inQuotes = true;
                }
                else if (ch == delimiter)
                {
                    currentRow.Add(field.ToString());
                    field.Clear();
                }
                else if (ch == '\r' || ch == '\n')
                {
                    if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                        i++;
                    currentRow.Add(field.ToString());
                    field.Clear();
                    if (currentRow.Count > 1 || currentRow[0].Length > 0)
                        rows.Add(currentRow.ToArray());
                    currentRow.Clear();
                }
                else
                {
                    field.Append(ch);
                }
            }
        }

        if (field.Length > 0 || currentRow.Count > 0)
        {
            currentRow.Add(field.ToString());
            if (currentRow.Count > 1 || currentRow[0].Length > 0)
                rows.Add(currentRow.ToArray());
        }

        return rows;
    }

    // ---- PDF Preview (Continuous Scroll) ------------------------------

    private async Task LoadPdfPreviewAsync()
    {
        PdfControlsPanel.Visibility = Visibility.Visible;
        PdfScrollViewer.Visibility = Visibility.Visible;

        _memoryStream = await PreviewService.LoadToMemoryStreamAsync(_session, _item);
        _pdfDoc = await PdfDocument.LoadFromStreamAsync(_memoryStream);

        PdfPagesPanel.Children.Clear();
        uint total = _pdfDoc.PageCount;
        PdfPageIndicator.Text = total == 1 ? "Page 1 of 1" : $"Page 1 of {total}";

        for (uint i = 0; i < total; i++)
        {
            using var page = _pdfDoc.GetPage(i);
            using var pageStream = new InMemoryRandomAccessStream();
            await page.RenderToStreamAsync(pageStream);
            pageStream.Seek(0);

            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(pageStream);

            var pageImage = new Image
            {
                Source = bitmap,
                Stretch = Stretch.Uniform,
                MaxWidth = 860,
                HorizontalAlignment = HorizontalAlignment.Center
            };

            var pageCard = new Border
            {
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                BorderBrush = Application.Current.Resources.TryGetValue("CardStrokeColorDefaultBrush", out var b) && b is Brush stroke ? stroke : null,
                Background = new SolidColorBrush(Microsoft.UI.Colors.White),
                Padding = new Thickness(0),
                Child = pageImage
            };

            var pageWrap = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center };
            pageWrap.Children.Add(pageCard);
            pageWrap.Children.Add(new TextBlock
            {
                Text = $"Page {i + 1} of {total}",
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = Application.Current.Resources.TryGetValue("TextFillColorTertiaryBrush", out var tb) && tb is Brush fg ? fg : null
            });

            PdfPagesPanel.Children.Add(pageWrap);
        }
    }

    private void ApplyPdfZoom(float zoom)
    {
        float clamped = Math.Clamp(zoom, 0.5f, 4.0f);
        PdfScrollViewer.ChangeView(null, null, clamped, disableAnimation: false);
        PdfZoomText.Text = $"{Math.Round(clamped * 100)}%";
    }

    private void PdfZoomInButton_Click(object sender, RoutedEventArgs e)
    {
        ApplyPdfZoom(PdfScrollViewer.ZoomFactor * 1.25f);
    }

    private void PdfZoomOutButton_Click(object sender, RoutedEventArgs e)
    {
        ApplyPdfZoom(PdfScrollViewer.ZoomFactor / 1.25f);
    }

    private void PdfResetZoomButton_Click(object sender, RoutedEventArgs e)
    {
        ApplyPdfZoom(1.0f);
    }

    private void PdfScrollViewer_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
    {
        PdfZoomText.Text = $"{Math.Round(PdfScrollViewer.ZoomFactor * 100)}%";

        if (_pdfDoc == null || _pdfDoc.PageCount == 0 || PdfPagesPanel.Children.Count == 0)
            return;

        double zoom = Math.Max(0.1, PdfScrollViewer.ZoomFactor);
        double viewportMid = (PdfScrollViewer.VerticalOffset + (PdfScrollViewer.ViewportHeight / 2.0)) / zoom;
        double accumY = PdfPagesPanel.Padding.Top;
        int currentPage = 1;

        for (int i = 0; i < PdfPagesPanel.Children.Count; i++)
        {
            if (PdfPagesPanel.Children[i] is FrameworkElement fe)
            {
                double nextY = accumY + fe.ActualHeight + PdfPagesPanel.Spacing;
                if (viewportMid <= nextY || i == PdfPagesPanel.Children.Count - 1)
                {
                    currentPage = i + 1;
                    break;
                }
                accumY = nextY;
            }
        }

        PdfPageIndicator.Text = $"Page {currentPage} of {_pdfDoc.PageCount}";
    }

    // ---- Media Preview ------------------------------------------------

    private Task LoadMediaPreviewAsync()
    {
        var ext = Path.GetExtension(_item.Name).ToLowerInvariant();
        bool isAudio = ext is ".mp3" or ".wav" or ".m4a" or ".flac" or ".aac" or ".wma" or ".ogg" or ".opus" or ".oga" or ".mp2" or ".aiff" or ".aif";

        MediaGlyphIcon.Glyph = isAudio ? "\uEC4F" : "\uE714";
        MediaFileNameText.Text = _item.Name;
        MediaMetaText.Text = $"{(isAudio ? "Audio" : "Video")} · {ext.TrimStart('.').ToUpperInvariant()} · {FormatBytes(_item.Size)}";

        var reg = ServiceContainer.Settings.Vault.Vaults.Find(v => v.Id == _session.VaultId);
        bool securePreviewOnly = reg?.SecurePreviewOnly ?? ServiceContainer.Settings.Vault.SecurePreviewOnly;
        MediaOpenExternalButton.Visibility = securePreviewOnly ? Visibility.Collapsed : Visibility.Visible;

        MediaPreviewPanel.Visibility = Visibility.Visible;
        return Task.CompletedTask;
    }

    // ---- File Details (unsupported preview types) ---------------------

    private void ShowFileDetails()
    {
        FileDetailsPanel.Visibility = Visibility.Visible;
        DetailFileNameText.Text = _item.Name;

        var ext = Path.GetExtension(_item.Name);
        DetailTypeText.Text = string.IsNullOrEmpty(ext)
            ? "File"
            : $"{ext.TrimStart('.').ToUpperInvariant()} File";

        DetailSizeText.Text = FormatBytes(_item.Size);
        DetailCreatedText.Text = _item.CreatedTimeUtc.ToLocalTime().ToString("f");
        DetailModifiedText.Text = _item.ModifiedTimeUtc.ToLocalTime().ToString("f");
        DetailHashText.Text = string.IsNullOrEmpty(_item.Sha256) ? "—" : _item.Sha256;

        var reg = ServiceContainer.Settings.Vault.Vaults.Find(v => v.Id == _session.VaultId);
        bool securePreviewOnly = reg?.SecurePreviewOnly ?? ServiceContainer.Settings.Vault.SecurePreviewOnly;
        DetailOpenWithAppButton.Visibility = securePreviewOnly ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void DetailOpenWithAppButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await TempOpenService.OpenWithDefaultAppAsync(
                _session,
                _item,
                useGenericName: ServiceContainer.Settings.Vault.TempGenericNames);
        }
        catch (Exception ex)
        {
            ShowError($"Could not open file: {ex.Message}");
        }
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes:N0} bytes";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB ({bytes:N0} bytes)";
        if (bytes < 1024 * 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):F2} MB ({bytes:N0} bytes)";
        return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB ({bytes:N0} bytes)";
    }

    // ---- Common -------------------------------------------------------

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorPanel.Visibility = Visibility.Visible;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
