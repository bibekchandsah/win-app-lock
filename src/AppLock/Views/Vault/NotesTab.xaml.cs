using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AppLock.Models.Vault;
using AppLock.Services.Vault;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI.Text;

namespace AppLock.Views.Vault;

public sealed class NoteListItemVm : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public NoteIndexEntry Entry { get; private set; }
    public Guid Id => Entry.Id;
    public string DisplayTitle => _lastTitle;
    public FontStyle TitleFontStyle => _lastTitleFontStyle;
    public Visibility PinnedVisibility => _lastPinnedVisibility;
    public Visibility SensitiveVisibility => _lastSensitiveVisibility;
    public Visibility AttachmentVisibility => _lastAttachmentVisibility;
    public string AttachmentTooltip => _lastAttachmentTooltip;
    public Visibility TagsVisibility => _lastTagsVisibility;
    public string TagsTooltip => _lastTagsTooltip;
    public ObservableCollection<string> TagChips { get; } = new();
    public string PreviewText => _lastPreviewText;
    public string UpdatedDisplay => _lastUpdatedDisplay;
    public string VaultLabel => _lastVaultLabel;
    public Visibility VaultLabelVisibility => _lastVaultLabelVisibility;

    private string _lastTitle;
    private FontStyle _lastTitleFontStyle;
    private Visibility _lastPinnedVisibility;
    private Visibility _lastSensitiveVisibility;
    private Visibility _lastAttachmentVisibility;
    private string _lastAttachmentTooltip;
    private Visibility _lastTagsVisibility;
    private string _lastTagsTooltip;
    private string _lastTagsSignature = string.Empty;
    private string _lastPreviewText;
    private string _lastUpdatedDisplay;
    private string _lastVaultLabel;
    private Visibility _lastVaultLabelVisibility;

    public NoteListItemVm(NoteIndexEntry entry, string? cachedPreview, string? vaultName = null)
    {
        Entry = entry;
        _lastTitle = ComputeTitle(entry);
        _lastTitleFontStyle = ComputeTitleFontStyle(entry);
        _lastPinnedVisibility = entry.IsPinned ? Visibility.Visible : Visibility.Collapsed;
        _lastSensitiveVisibility = entry.IsSensitive ? Visibility.Visible : Visibility.Collapsed;
        _lastAttachmentVisibility = (entry.AttachmentObjectIds?.Count ?? 0) > 0 ? Visibility.Visible : Visibility.Collapsed;
        _lastAttachmentTooltip = ComputeAttachmentTooltip(entry);
        _lastTagsVisibility = (entry.Tags?.Count ?? 0) > 0 ? Visibility.Visible : Visibility.Collapsed;
        _lastTagsTooltip = ComputeTagsTooltip(entry);
        SyncTagChips(entry);
        _lastPreviewText = ComputePreview(entry, cachedPreview);
        _lastUpdatedDisplay = ComputeUpdatedDisplay(entry);
        _lastVaultLabel = string.IsNullOrWhiteSpace(vaultName) ? string.Empty : $"• {vaultName}";
        _lastVaultLabelVisibility = string.IsNullOrWhiteSpace(vaultName) ? Visibility.Collapsed : Visibility.Visible;
    }

    public void UpdateFrom(NoteIndexEntry entry, string? cachedPreview, string? vaultName = null)
    {
        Entry = entry;

        string newTitle = ComputeTitle(entry);
        FontStyle newStyle = ComputeTitleFontStyle(entry);
        Visibility newPinned = entry.IsPinned ? Visibility.Visible : Visibility.Collapsed;
        Visibility newSensitive = entry.IsSensitive ? Visibility.Visible : Visibility.Collapsed;
        Visibility newAttach = (entry.AttachmentObjectIds?.Count ?? 0) > 0 ? Visibility.Visible : Visibility.Collapsed;
        string newAttachTip = ComputeAttachmentTooltip(entry);
        Visibility newTagsVis = (entry.Tags?.Count ?? 0) > 0 ? Visibility.Visible : Visibility.Collapsed;
        string newTagsTip = ComputeTagsTooltip(entry);
        string newPreview = ComputePreview(entry, cachedPreview);
        string newUpdated = ComputeUpdatedDisplay(entry);
        string newVaultLabel = string.IsNullOrWhiteSpace(vaultName) ? string.Empty : $"• {vaultName}";
        Visibility newVaultVis = string.IsNullOrWhiteSpace(vaultName) ? Visibility.Collapsed : Visibility.Visible;

        SyncTagChips(entry);

        if (_lastTitle != newTitle) { _lastTitle = newTitle; Raise(nameof(DisplayTitle)); }
        if (_lastTitleFontStyle != newStyle) { _lastTitleFontStyle = newStyle; Raise(nameof(TitleFontStyle)); }
        if (_lastPinnedVisibility != newPinned) { _lastPinnedVisibility = newPinned; Raise(nameof(PinnedVisibility)); }
        if (_lastSensitiveVisibility != newSensitive) { _lastSensitiveVisibility = newSensitive; Raise(nameof(SensitiveVisibility)); }
        if (_lastAttachmentVisibility != newAttach) { _lastAttachmentVisibility = newAttach; Raise(nameof(AttachmentVisibility)); }
        if (_lastAttachmentTooltip != newAttachTip) { _lastAttachmentTooltip = newAttachTip; Raise(nameof(AttachmentTooltip)); }
        if (_lastTagsVisibility != newTagsVis) { _lastTagsVisibility = newTagsVis; Raise(nameof(TagsVisibility)); }
        if (_lastTagsTooltip != newTagsTip) { _lastTagsTooltip = newTagsTip; Raise(nameof(TagsTooltip)); }
        if (_lastPreviewText != newPreview) { _lastPreviewText = newPreview; Raise(nameof(PreviewText)); }
        if (_lastUpdatedDisplay != newUpdated) { _lastUpdatedDisplay = newUpdated; Raise(nameof(UpdatedDisplay)); }
        if (_lastVaultLabel != newVaultLabel) { _lastVaultLabel = newVaultLabel; Raise(nameof(VaultLabel)); }
        if (_lastVaultLabelVisibility != newVaultVis) { _lastVaultLabelVisibility = newVaultVis; Raise(nameof(VaultLabelVisibility)); }
    }

    private void SyncTagChips(NoteIndexEntry entry)
    {
        var tags = entry.Tags ?? new List<string>();
        string sig = string.Join("\0", tags);
        if (string.Equals(sig, _lastTagsSignature, StringComparison.Ordinal)) return;
        _lastTagsSignature = sig;
        TagChips.Clear();
        foreach (var t in tags)
            TagChips.Add($"#{t}");
    }

    private static string ComputeTagsTooltip(NoteIndexEntry entry) =>
        entry.Tags == null || entry.Tags.Count == 0
            ? string.Empty
            : string.Join(", ", entry.Tags.Select(t => $"#{t}"));

    private static string ComputeAttachmentTooltip(NoteIndexEntry entry)
    {
        int count = entry.AttachmentObjectIds?.Count ?? 0;
        return count == 1 ? "1 attachment" : $"{count} attachments";
    }

    private static string ComputeTitle(NoteIndexEntry entry) =>
        string.IsNullOrWhiteSpace(entry.Title) ? "Untitled note" : entry.Title;

    private static FontStyle ComputeTitleFontStyle(NoteIndexEntry entry) =>
        string.IsNullOrWhiteSpace(entry.Title) ? FontStyle.Italic : FontStyle.Normal;

    private static string ComputeUpdatedDisplay(NoteIndexEntry entry) =>
        entry.UpdatedAtUtc.ToLocalTime() is var local && local.Date == DateTime.Today
            ? $"Today, {local:h:mm tt}"
            : local.ToString("MMM d, yyyy");

    private static string ComputePreview(NoteIndexEntry entry, string? cachedPreview)
    {
        if (entry.IsSensitive) return "Sensitive note";
        if (!string.IsNullOrWhiteSpace(cachedPreview)) return cachedPreview;
        return entry.BodyPlaintextLength > 0 ? $"{entry.BodyPlaintextLength} bytes" : "Empty note";
    }

    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed partial class NotesTab : UserControl
{
    private const int AutosaveDebounceMs = 800;

    private VaultSession? _session;
    private NotesService? _notesService;
    private bool _multiVaultMode;
    private readonly List<VaultSession> _allSessions = new();
    private readonly Dictionary<Guid, NotesService> _servicesByVaultId = new();
    private readonly Dictionary<Guid, VaultSession> _sessionsByVaultId = new();
    private readonly Dictionary<Guid, Guid> _noteOwnerVaultId = new();
    private readonly ObservableCollection<NoteListItemVm> _displayedNotes = new();
    private readonly NotesSearchService _searchService = new();
    private readonly Dictionary<Guid, string> _previewCache = new();
    private NoteIndexEntry? _activeNote;
    private string _activeFilter = "all";
    private string? _selectedTag;
    private string _sortOrder = "updated";
    private bool _loadingEditor;
    private bool _suppressListSelection;
    private bool _isDirty;
    private bool _isSaving;
    private string _loadedTitle = string.Empty;
    private string _loadedBody = string.Empty;
    private string _editorMode = "auto";
    private bool _syncingRichBox;
    private string _activeHighlightHex = "#FFE600";
    private string _lastSidebarTagsSignature = string.Empty;
    private int _previewLoadGeneration;
    private ScrollViewer? _editorScrollViewer;
    private bool _syncingScroll;
    private DispatcherTimer? _autosaveTimer;

    private static string NormalizeLineEndings(string? text) =>
        (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');

    public void RefreshNotes() => RefreshNoteList();

    public event EventHandler? VaultDataChanged;

    public NotesTab()
    {
        InitializeComponent();
        NotesListView.ItemsSource = _displayedNotes;
        _autosaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(AutosaveDebounceMs) };
        _autosaveTimer.Tick += async (_, _) =>
        {
            _autosaveTimer.Stop();
            await SaveActiveNoteAsync();
        };
        NoteBodyBox.Loaded += (_, _) => EnsureEditorScrollViewerHooked();
        // handledEventsToo: true because RichEditBox's internal editing surface marks Tapped handled.
        NoteRichBox.AddHandler(UIElement.TappedEvent, new TappedEventHandler(NoteRichBox_Tapped), true);
    }

    private void EnsureEditorScrollViewerHooked()
    {
        if (_editorScrollViewer != null) return;
        _editorScrollViewer = FindVisualChild<ScrollViewer>(NoteBodyBox);
        if (_editorScrollViewer != null)
        {
            _editorScrollViewer.ViewChanged += EditorScrollViewer_ViewChanged;
        }
    }

    private static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject
    {
        int count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            var nested = FindVisualChild<T>(child);
            if (nested != null) return nested;
        }
        return null;
    }

    private void EditorScrollViewer_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_syncingScroll || (_editorMode != "split" && _editorMode != "auto") || _editorScrollViewer == null || PreviewScrollViewer == null)
            return;
        if (_editorScrollViewer.ScrollableHeight <= 0 || PreviewScrollViewer.ScrollableHeight <= 0)
            return;

        double ratio = Math.Clamp(_editorScrollViewer.VerticalOffset / _editorScrollViewer.ScrollableHeight, 0, 1);
        _syncingScroll = true;
        try
        {
            PreviewScrollViewer.ChangeView(null, ratio * PreviewScrollViewer.ScrollableHeight, null, disableAnimation: true);
        }
        finally
        {
            _syncingScroll = false;
        }
    }

    private void PreviewScrollViewer_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_syncingScroll || (_editorMode != "split" && _editorMode != "auto") || _editorScrollViewer == null || PreviewScrollViewer == null)
            return;
        if (_editorScrollViewer.ScrollableHeight <= 0 || PreviewScrollViewer.ScrollableHeight <= 0)
            return;

        double ratio = Math.Clamp(PreviewScrollViewer.VerticalOffset / PreviewScrollViewer.ScrollableHeight, 0, 1);
        _syncingScroll = true;
        try
        {
            _editorScrollViewer.ChangeView(null, ratio * _editorScrollViewer.ScrollableHeight, null, disableAnimation: true);
        }
        finally
        {
            _syncingScroll = false;
        }
    }

    public void AttachSession(VaultSession session)
    {
        _multiVaultMode = false;
        _allSessions.Clear();
        _servicesByVaultId.Clear();
        _sessionsByVaultId.Clear();
        _noteOwnerVaultId.Clear();

        _session = session;
        _notesService = new NotesService(session);
        _allSessions.Add(session);
        _sessionsByVaultId[session.VaultId] = session;
        _servicesByVaultId[session.VaultId] = _notesService;

        _searchService.Clear();
        _previewCache.Clear();
        _lastSidebarTagsSignature = string.Empty;
        _previewLoadGeneration++;
        _selectedTag = null;
        _activeNote = null;
        ShowEmptyEditor();
        RefreshNoteList();
        _ = LoadMissingPreviewsAsync(_previewLoadGeneration);
    }

    public void AttachSessions(IReadOnlyList<VaultSession> sessions)
    {
        _multiVaultMode = true;
        _allSessions.Clear();
        _servicesByVaultId.Clear();
        _sessionsByVaultId.Clear();
        _noteOwnerVaultId.Clear();

        foreach (var s in sessions)
        {
            _allSessions.Add(s);
            _sessionsByVaultId[s.VaultId] = s;
            _servicesByVaultId[s.VaultId] = new NotesService(s);
        }

        _session = _allSessions.FirstOrDefault();
        _notesService = _session != null ? _servicesByVaultId[_session.VaultId] : null;

        _searchService.Clear();
        _previewCache.Clear();
        _lastSidebarTagsSignature = string.Empty;
        _previewLoadGeneration++;
        _selectedTag = null;
        _activeNote = null;
        ShowEmptyEditor();
        RefreshNoteList();
        _ = LoadMissingPreviewsAsync(_previewLoadGeneration);
    }

    private List<NoteIndexEntry> CollectAllNotesAndOwners()
    {
        _noteOwnerVaultId.Clear();
        var combined = new List<NoteIndexEntry>();
        foreach (var s in _allSessions)
        {
            if (!_servicesByVaultId.TryGetValue(s.VaultId, out var svc)) continue;
            foreach (var note in svc.GetAllNotes())
            {
                _noteOwnerVaultId[note.Id] = s.VaultId;
                combined.Add(note);
            }
        }
        return combined;
    }

    private NotesService? GetServiceForNote(Guid noteId)
    {
        if (_noteOwnerVaultId.TryGetValue(noteId, out var vid) && _servicesByVaultId.TryGetValue(vid, out var svc))
            return svc;
        return _notesService;
    }

    private VaultSession? GetSessionForNote(Guid noteId)
    {
        if (_noteOwnerVaultId.TryGetValue(noteId, out var vid) && _sessionsByVaultId.TryGetValue(vid, out var sess))
            return sess;
        return _session;
    }

    private string? GetVaultLabelForNote(Guid noteId)
    {
        if (!_multiVaultMode) return null;
        var sess = GetSessionForNote(noteId);
        return sess?.VaultName;
    }

    private void SetActiveOwnerForNote(Guid noteId)
    {
        if (!_multiVaultMode) return;
        if (_noteOwnerVaultId.TryGetValue(noteId, out var vid))
        {
            if (_sessionsByVaultId.TryGetValue(vid, out var sess)) _session = sess;
            if (_servicesByVaultId.TryGetValue(vid, out var svc)) _notesService = svc;
        }
    }

    public void CancelPendingSave()
    {
        _autosaveTimer?.Stop();
        _isDirty = false;
    }

    public void ClearSession()
    {
        _autosaveTimer?.Stop();
        _isDirty = false;
        _previewLoadGeneration++;
        _lastSidebarTagsSignature = string.Empty;
        _searchService.Clear();
        _previewCache.Clear();
        _multiVaultMode = false;
        _allSessions.Clear();
        _servicesByVaultId.Clear();
        _sessionsByVaultId.Clear();
        _noteOwnerVaultId.Clear();
        _selectedTag = null;
        _activeNote = null;
        _session = null;
        _notesService = null;
        _loadedTitle = string.Empty;
        _loadedBody = string.Empty;
        _loadingEditor = true;
        try
        {
            NoteTitleBox.Text = string.Empty;
            NoteBodyBox.Text = string.Empty;
            if (MarkdownPreviewHost != null) MarkdownPreviewHost.Content = null;
        }
        finally
        {
            _loadingEditor = false;
        }
        _displayedNotes.Clear();
        SidebarTagsPanel.Children.Clear();
        TagsSectionHeader.Visibility = Visibility.Collapsed;
        ShowEmptyEditor();
    }

    private async Task LoadMissingPreviewsAsync(int generation)
    {
        if (_allSessions.Count == 0) return;

        var missing = new List<(NoteIndexEntry Entry, NotesService Service)>();
        foreach (var entry in CollectAllNotesAndOwners())
        {
            if (entry.IsSensitive || _previewCache.ContainsKey(entry.Id)) continue;
            var svc = GetServiceForNote(entry.Id);
            if (svc != null) missing.Add((entry, svc));
        }
        if (missing.Count == 0) return;

        var results = await Task.Run(() =>
        {
            var list = new List<(NoteIndexEntry Entry, string Body, string Preview)>(missing.Count);
            foreach (var (entry, svc) in missing)
            {
                if (generation != _previewLoadGeneration) break;
                try
                {
                    string body = svc.ReadNoteBody(entry);
                    list.Add((entry, body, MakePreview(body)));
                }
                catch
                {
                    // Skip unreadable objects; fallback size display remains.
                }
            }
            return list;
        });

        if (generation != _previewLoadGeneration) return;

        foreach (var (entry, body, preview) in results)
        {
            _searchService.SetCachedBody(entry.Id, body);
            _previewCache[entry.Id] = preview;

            var vm = _displayedNotes.FirstOrDefault(v => v.Id == entry.Id);
            vm?.UpdateFrom(entry, preview, GetVaultLabelForNote(entry.Id));
        }
    }

    public async Task FlushPendingSaveAsync()
    {
        _autosaveTimer?.Stop();
        if (_isDirty && _activeNote != null)
        {
            await SaveActiveNoteAsync();
        }
    }

    private void RefreshSidebarTags(IReadOnlyList<NoteIndexEntry> all)
    {
        if (SidebarTagsPanel == null || TagsSectionHeader == null) return;

        var tagCounts = all
            .Where(n => !n.IsArchived)
            .SelectMany(n => n.Tags)
            .GroupBy(t => t, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Tag: g.First(), Count: g.Count()))
            .OrderBy(t => t.Tag, StringComparer.OrdinalIgnoreCase)
            .ToList();

        string sig = $"{_activeFilter}|{_selectedTag}|" + string.Join(";", tagCounts.Select(t => $"{t.Tag}:{t.Count}"));
        if (string.Equals(sig, _lastSidebarTagsSignature, StringComparison.Ordinal))
            return;
        _lastSidebarTagsSignature = sig;

        SidebarTagsPanel.Children.Clear();

        TagsSectionHeader.Visibility = tagCounts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (tag, count) in tagCounts)
        {
            bool isSelected = _activeFilter == "tag" && string.Equals(_selectedTag, tag, StringComparison.OrdinalIgnoreCase);
            var btn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(10, 4, 10, 4),
                CornerRadius = new CornerRadius(5),
                BorderThickness = new Thickness(0),
                Background = isSelected
                    ? (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"]
                    : new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Content = new Grid
                {
                    Children =
                    {
                        new TextBlock { Text = $"#{tag}", FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Left, TextTrimming = TextTrimming.CharacterEllipsis },
                        new TextBlock { Text = count.ToString(), FontSize = 11, Opacity = 0.6, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center }
                    }
                }
            };
            string capturedTag = tag;
            ToolTipService.SetToolTip(btn, $"#{tag} ({count})");
            btn.Click += (_, _) =>
            {
                _activeFilter = "tag";
                _selectedTag = capturedTag;
                FilterListView.SelectedItem = null;
                RefreshNoteList();
            };

            var tagMenu = new MenuFlyout();
            var renameTagItem = new MenuFlyoutItem
            {
                Text = "Rename tag…",
                Icon = new FontIcon { Glyph = "\uE8AC" }
            };
            renameTagItem.Click += async (_, _) => await RenameTagAcrossAllNotesAsync(capturedTag);
            tagMenu.Items.Add(renameTagItem);

            var deleteTagItem = new MenuFlyoutItem
            {
                Text = "Remove tag from all notes",
                Icon = new FontIcon { Glyph = "\uE74D" }
            };
            deleteTagItem.Click += async (_, _) => await DeleteTagAcrossAllNotesAsync(capturedTag);
            tagMenu.Items.Add(deleteTagItem);
            btn.ContextFlyout = tagMenu;

            SidebarTagsPanel.Children.Add(btn);
        }
    }

    private void TagScrollViewer_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not ScrollViewer sv || sv.ScrollableWidth <= 0) return;
        var props = e.GetCurrentPoint(sv).Properties;
        if (props.IsHorizontalMouseWheel) return;
        double delta = props.MouseWheelDelta;
        if (delta != 0)
        {
            sv.ChangeView(sv.HorizontalOffset - delta, null, null, disableAnimation: true);
            e.Handled = true;
        }
    }

    private void RefreshEditorTagChips(NoteIndexEntry entry)
    {
        if (EditorTagChipsPanel == null) return;
        EditorTagChipsPanel.Children.Clear();
        foreach (var tag in entry.Tags)
        {
            string captured = tag;
            var removeBtn = new Button
            {
                Content = new FontIcon
                {
                    Glyph = "\uE711",
                    FontSize = 8,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                },
                Width = 16,
                Height = 16,
                Padding = new Thickness(0),
                MinWidth = 0,
                MinHeight = 0,
                CornerRadius = new CornerRadius(8),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0)
            };
            ToolTipService.SetToolTip(removeBtn, $"Remove tag #{tag}");
            removeBtn.Click += async (_, _) => await RemoveTagAsync(captured);

            var chip = new Border
            {
                Height = 24,
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(9, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 3,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = $"#{tag}",
                            FontSize = 11.5,
                            VerticalAlignment = VerticalAlignment.Center,
                            Margin = new Thickness(0, 0, 0, 1)
                        },
                        removeBtn
                    }
                }
            };
            ToolTipService.SetToolTip(chip, $"#{tag}");
            EditorTagChipsPanel.Children.Add(chip);
        }
    }

    private async void AddTagBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter || _notesService == null || _activeNote == null) return;
        e.Handled = true;
        string raw = AddTagBox.Text?.Trim() ?? string.Empty;
        AddTagBox.Text = string.Empty;
        if (raw.Length == 0) return;

        var combined = NotesService.NormalizeTags(_activeNote.Tags.Append(raw));
        if (combined.Count == _activeNote.Tags.Count) return;

        try
        {
            _activeNote = await Task.Run(() => _notesService.UpdateMetadata(_activeNote.Id, tags: combined));
            RefreshEditorTagChips(_activeNote);
            RefreshNoteList(selectNoteId: _activeNote.Id);
        }
        catch
        {
            SetSaveStatus("Unable to save", isError: true, showChip: true);
        }
    }

    private async Task RemoveTagAsync(string tag)
    {
        if (_notesService == null || _activeNote == null) return;
        var updatedTags = _activeNote.Tags.Where(t => !string.Equals(t, tag, StringComparison.OrdinalIgnoreCase)).ToList();
        try
        {
            _activeNote = await Task.Run(() => _notesService.UpdateMetadata(_activeNote.Id, tags: updatedTags));
            RefreshEditorTagChips(_activeNote);
            RefreshNoteList(selectNoteId: _activeNote.Id);
        }
        catch
        {
            SetSaveStatus("Unable to save", isError: true, showChip: true);
        }
    }

    private void RefreshNoteList(Guid? selectNoteId = null)
    {
        if (_allSessions.Count == 0) return;
        var all = CollectAllNotesAndOwners();
        RefreshSidebarTags(all);

        string query = NoteSearchBox?.Text?.Trim() ?? string.Empty;
        var list = _searchService.Search(
            all,
            query,
            filter: _activeFilter,
            selectedTag: _selectedTag,
            sortOrder: _sortOrder,
            bodyLoader: entry => GetServiceForNote(entry.Id)?.ReadNoteBody(entry) ?? string.Empty);

        // Smooth in-place diff update (no full list clear/flicker or scroll reset).
        var targetIds = new HashSet<Guid>(list.Select(e => e.Id));
        for (int i = _displayedNotes.Count - 1; i >= 0; i--)
        {
            if (!targetIds.Contains(_displayedNotes[i].Id))
                _displayedNotes.RemoveAt(i);
        }

        for (int i = 0; i < list.Count; i++)
        {
            var entry = list[i];
            _previewCache.TryGetValue(entry.Id, out var preview);
            string? vaultLabel = GetVaultLabelForNote(entry.Id);

            int existingIdx = -1;
            for (int j = i; j < _displayedNotes.Count; j++)
            {
                if (_displayedNotes[j].Id == entry.Id)
                {
                    existingIdx = j;
                    break;
                }
            }

            if (existingIdx >= 0)
            {
                var existing = _displayedNotes[existingIdx];
                existing.UpdateFrom(entry, preview, vaultLabel);
                if (existingIdx != i)
                {
                    _suppressListSelection = true;
                    try
                    {
                        _displayedNotes.RemoveAt(existingIdx);
                        _displayedNotes.Insert(i, existing);
                    }
                    finally
                    {
                        _suppressListSelection = false;
                    }
                }
            }
            else
            {
                _displayedNotes.Insert(i, new NoteListItemVm(entry, preview, vaultLabel));
            }
        }

        bool hasItems = _displayedNotes.Count > 0;
        NotesEmptyState.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;
        if (!hasItems)
        {
            NotesEmptyTitle.Text = !string.IsNullOrEmpty(query) ? "No matching notes" : "No notes yet";
            NotesEmptyDesc.Text = !string.IsNullOrEmpty(query)
                ? $"Nothing matches \"{query}\"."
                : (_activeFilter == "archived" ? "Archived notes appear here." : "Click New note to create an encrypted note.");
        }

        Guid? targetId = selectNoteId ?? _activeNote?.Id;
        if (targetId.HasValue)
        {
            var match = _displayedNotes.FirstOrDefault(v => v.Id == targetId.Value);
            if (!ReferenceEquals(NotesListView.SelectedItem, match))
            {
                _suppressListSelection = true;
                try { NotesListView.SelectedItem = match; }
                finally { _suppressListSelection = false; }
            }
        }

        if (list.Any(n => !n.IsSensitive && !_previewCache.ContainsKey(n.Id)))
        {
            _ = LoadMissingPreviewsAsync(_previewLoadGeneration);
        }
    }

    private void ShowEmptyEditor()
    {
        EditorEmptyState.Visibility = Visibility.Visible;
        EditorPanel.Visibility = Visibility.Collapsed;
        SaveStatusBadge.Visibility = Visibility.Collapsed;
        RetrySaveButton.Visibility = Visibility.Collapsed;
    }

    private void ShowEditorFor(NoteIndexEntry entry, string body)
    {
        _loadingEditor = true;
        try
        {
            _activeNote = entry;
            EditorEmptyState.Visibility = Visibility.Collapsed;
            EditorPanel.Visibility = Visibility.Visible;
            NoteTitleBox.Text = entry.Title;
            NoteBodyBox.Text = body;
            if (_editorMode == "auto" && NoteRichBox != null)
                LoadMarkdownIntoRichBox(body);
            _loadedTitle = NormalizeLineEndings(NoteTitleBox.Text);
            _loadedBody = NormalizeLineEndings(NoteBodyBox.Text);
            RefreshEditorTagChips(entry);
            UpdateMarkdownPreview();
            UpdateOverflowMenuLabels(entry);
            SetSaveStatus("Saved", isError: false, showChip: true);
            _isDirty = false;
            _autosaveTimer?.Stop();
        }
        finally
        {
            _loadingEditor = false;
        }
    }

    private void UpdateOverflowMenuLabels(NoteIndexEntry entry)
    {
        PinNoteMenuItem.Text = entry.IsPinned ? "Unpin" : "Pin";
        ArchiveNoteMenuItem.Text = entry.IsArchived ? "Restore" : "Archive";
        SensitiveNoteMenuItem.Text = entry.IsSensitive ? "Remove sensitive flag" : "Mark sensitive";
    }

    private void SetSaveStatus(string text, bool isError, bool showChip)
    {
        SaveStatusBadge.Visibility = showChip ? Visibility.Visible : Visibility.Collapsed;
        SaveStatusText.Text = text;
        RetrySaveButton.Visibility = isError ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string MakePreview(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return "Empty note";
        string firstLine = body.Replace("\r\n", "\n").Replace('\r', '\n')
            .Split('\n')
            .Select(l => l.Trim())
            .FirstOrDefault(l => l.Length > 0) ?? "Empty note";
        return firstLine.Length > 90 ? firstLine[..90] + "…" : firstLine;
    }

    private async void NewNoteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_notesService == null) return;
        await FlushPendingSaveAsync();

        // Reuse the current empty note if one is already open.
        if (_activeNote != null &&
            string.IsNullOrWhiteSpace(NoteTitleBox.Text) &&
            string.IsNullOrWhiteSpace(NoteBodyBox.Text))
        {
            NoteTitleBox.Focus(FocusState.Programmatic);
            SetSaveStatus("Note is already empty", isError: false, showChip: true);
            return;
        }

        // Reuse an existing empty non-archived note instead of creating duplicate empty notes.
        var existingEmpty = CollectAllNotesAndOwners()
            .FirstOrDefault(n => !n.IsArchived &&
                                 string.IsNullOrWhiteSpace(n.Title) &&
                                 n.BodyPlaintextLength == 0);
        if (existingEmpty != null)
        {
            SetActiveOwnerForNote(existingEmpty.Id);
            if (_activeFilter == "archived" || _activeFilter == "pinned" || _activeFilter == "tag")
            {
                _activeFilter = "all";
                _selectedTag = null;
                FilterListView.SelectedIndex = 0;
            }
            _previewCache[existingEmpty.Id] = "Empty note";
            ShowEditorFor(existingEmpty, string.Empty);
            RefreshNoteList(selectNoteId: existingEmpty.Id);
            NoteTitleBox.Focus(FocusState.Programmatic);
            SetSaveStatus("Opened empty note", isError: false, showChip: true);
            return;
        }

        try
        {
            var created = await Task.Run(() => _notesService.CreateNote(title: string.Empty, body: string.Empty));
            if (_session != null) _noteOwnerVaultId[created.Id] = _session.VaultId;
            _previewCache[created.Id] = "Empty note";
            if (_activeFilter == "archived" || _activeFilter == "pinned" || _activeFilter == "tag")
            {
                _activeFilter = "all";
                _selectedTag = null;
                FilterListView.SelectedIndex = 0;
            }
            ShowEditorFor(created, string.Empty);
            RefreshNoteList(selectNoteId: created.Id);
            NoteTitleBox.Focus(FocusState.Programmatic);
        }
        catch
        {
            SetSaveStatus("Unable to save", isError: true, showChip: true);
        }
    }

    private void FilterListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FilterListView.SelectedItem is ListViewItem item && item.Tag is string tag)
        {
            _activeFilter = tag;
            _selectedTag = null;
            RefreshNoteList();
        }
    }

    private void SortComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SortComboBox.SelectedItem is ComboBoxItem item && item.Tag is string tag)
        {
            _sortOrder = tag;
            RefreshNoteList();
        }
    }

    private void NoteSearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        RefreshNoteList();
    }

    private async void NotesListView_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (_notesService == null) return;
        if (e.OriginalSource is not FrameworkElement fe || fe.DataContext is not NoteListItemVm vm)
            return;

        e.Handled = true;
        if (_activeNote?.Id != vm.Id)
        {
            await OpenNoteAsync(vm.Entry);
        }

        var entry = _activeNote ?? vm.Entry;
        var flyout = new MenuFlyout();

        var pinItem = new MenuFlyoutItem
        {
            Text = entry.IsPinned ? "Unpin" : "Pin",
            Icon = new FontIcon { Glyph = "\uE718" }
        };
        pinItem.Click += PinNoteMenuItem_Click;
        flyout.Items.Add(pinItem);

        var archiveItem = new MenuFlyoutItem
        {
            Text = entry.IsArchived ? "Restore" : "Archive",
            Icon = new FontIcon { Glyph = "\uE7B8" }
        };
        archiveItem.Click += ArchiveNoteMenuItem_Click;
        flyout.Items.Add(archiveItem);

        var sensitiveItem = new MenuFlyoutItem
        {
            Text = entry.IsSensitive ? "Remove sensitive flag" : "Mark sensitive",
            Icon = new FontIcon { Glyph = "\uE72E" }
        };
        sensitiveItem.Click += SensitiveNoteMenuItem_Click;
        flyout.Items.Add(sensitiveItem);

        var dupItem = new MenuFlyoutItem
        {
            Text = "Duplicate",
            Icon = new FontIcon { Glyph = "\uE8C8" }
        };
        dupItem.Click += DuplicateNoteMenuItem_Click;
        flyout.Items.Add(dupItem);

        var attachItem = new MenuFlyoutItem
        {
            Text = "Attachments…",
            Icon = new FontIcon { Glyph = "\uE723" }
        };
        attachItem.Click += AttachmentsMenuItem_Click;
        flyout.Items.Add(attachItem);

        var copyItem = new MenuFlyoutItem
        {
            Text = "Copy note",
            Icon = new FontIcon { Glyph = "\uE8C8" }
        };
        copyItem.Click += CopyNoteMenuItem_Click;
        flyout.Items.Add(copyItem);

        var exportSub = new MenuFlyoutSubItem
        {
            Text = "Export as",
            Icon = new FontIcon { Glyph = "\uEDE1" }
        };
        foreach (var (label, fmt) in new[] { ("Plain text (.txt)", "txt"), ("Markdown (.md)", "md"), ("Word document (.docx)", "docx"), ("PDF (.pdf)", "pdf") })
        {
            var mi = new MenuFlyoutItem { Text = label, Tag = fmt };
            mi.Click += ExportNoteMenuItem_Click;
            exportSub.Items.Add(mi);
        }
        flyout.Items.Add(exportSub);

        flyout.Items.Add(new MenuFlyoutSeparator());

        var deleteItem = new MenuFlyoutItem
        {
            Text = "Delete",
            Icon = new FontIcon { Glyph = "\uE74D" }
        };
        deleteItem.Click += DeleteNoteMenuItem_Click;
        flyout.Items.Add(deleteItem);

        flyout.ShowAt(fe, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions
        {
            Position = e.GetPosition(fe)
        });
    }

    private async Task OpenNoteAsync(NoteIndexEntry entry)
    {
        var svc = GetServiceForNote(entry.Id);
        if (svc == null) return;
        await FlushPendingSaveAsync();
        SetActiveOwnerForNote(entry.Id);

        _suppressListSelection = true;
        try
        {
            var match = _displayedNotes.FirstOrDefault(v => v.Id == entry.Id);
            if (!ReferenceEquals(NotesListView.SelectedItem, match))
                NotesListView.SelectedItem = match;
        }
        finally
        {
            _suppressListSelection = false;
        }

        try
        {
            string body = await Task.Run(() => svc.ReadNoteBody(entry));
            _searchService.SetCachedBody(entry.Id, body);
            if (!entry.IsSensitive)
                _previewCache[entry.Id] = MakePreview(body);
            ShowEditorFor(entry, body);
        }
        catch
        {
            _activeNote = entry;
            EditorEmptyState.Visibility = Visibility.Collapsed;
            EditorPanel.Visibility = Visibility.Visible;
            _loadingEditor = true;
            NoteTitleBox.Text = entry.Title;
            NoteBodyBox.Text = string.Empty;
            _loadingEditor = false;
            SetSaveStatus("Unable to decrypt note", isError: true, showChip: true);
        }
    }

    private async void NotesListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressListSelection) return;
        if (NotesListView.SelectedItem is not NoteListItemVm vm || _notesService == null)
            return;

        if (_activeNote?.Id == vm.Id) return;

        await OpenNoteAsync(vm.Entry);
    }

    private void NoteTitleBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loadingEditor || _activeNote == null) return;
        if (NormalizeLineEndings(NoteTitleBox.Text) == _loadedTitle &&
            NormalizeLineEndings(NoteBodyBox.Text) == _loadedBody)
            return;
        MarkDirtyAndScheduleSave();
    }

    private void NoteBodyBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loadingEditor || _activeNote == null) return;
        if (_editorMode != "edit") UpdateMarkdownPreview();
        if (NormalizeLineEndings(NoteTitleBox.Text) == _loadedTitle &&
            NormalizeLineEndings(NoteBodyBox.Text) == _loadedBody)
            return;
        MarkDirtyAndScheduleSave();
    }

    private async Task RenameTagAcrossAllNotesAsync(string oldTag)
    {
        if (_notesService == null || _session == null || XamlRoot == null) return;
        var box = new TextBox
        {
            Text = oldTag,
            PlaceholderText = "New tag name",
            MaxLength = NotesService.MaxTagLength,
            MinWidth = 240
        };
        box.SelectAll();

        var dlg = new ContentDialog
        {
            Title = $"Rename tag \"#{oldTag}\"",
            Content = box,
            PrimaryButtonText = "Rename",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };

        if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
        var normalized = NotesService.NormalizeTags(new[] { box.Text });
        if (normalized.Count == 0) return;
        string newTag = normalized[0];
        if (string.Equals(oldTag, newTag, StringComparison.Ordinal)) return;

        foreach (var sess in _allSessions)
        {
            bool anyChanged = false;
            foreach (var note in sess.Index.Notes)
            {
                if (!note.Tags.Any(t => string.Equals(t, oldTag, StringComparison.OrdinalIgnoreCase)))
                    continue;
                note.Tags = NotesService.NormalizeTags(note.Tags.Select(t =>
                    string.Equals(t, oldTag, StringComparison.OrdinalIgnoreCase) ? newTag : t));
                anyChanged = true;
            }
            if (anyChanged)
            {
                sess.Index.Revision++;
                sess.Index.Updated = DateTime.UtcNow;
                await Task.Run(() => VaultStorage.SaveIndex(sess.VaultPath, sess.Index, sess.IndexKey));
            }
        }
        if (_activeFilter == "tag" && string.Equals(_selectedTag, oldTag, StringComparison.OrdinalIgnoreCase))
            _selectedTag = newTag;
        if (_activeNote != null) RefreshEditorTagChips(_activeNote);
        RefreshNoteList(selectNoteId: _activeNote?.Id);
    }

    private async Task DeleteTagAcrossAllNotesAsync(string tagToDelete)
    {
        if (_notesService == null || _session == null) return;
        foreach (var sess in _allSessions)
        {
            bool anyChanged = false;
            foreach (var note in sess.Index.Notes)
            {
                int removed = note.Tags.RemoveAll(t => string.Equals(t, tagToDelete, StringComparison.OrdinalIgnoreCase));
                if (removed > 0) anyChanged = true;
            }
            if (anyChanged)
            {
                sess.Index.Revision++;
                sess.Index.Updated = DateTime.UtcNow;
                await Task.Run(() => VaultStorage.SaveIndex(sess.VaultPath, sess.Index, sess.IndexKey));
            }
        }
        if (_activeFilter == "tag" && string.Equals(_selectedTag, tagToDelete, StringComparison.OrdinalIgnoreCase))
        {
            _activeFilter = "all";
            _selectedTag = null;
            FilterListView.SelectedIndex = 0;
        }
        if (_activeNote != null) RefreshEditorTagChips(_activeNote);
        RefreshNoteList(selectNoteId: _activeNote?.Id);
    }

    private void UpdateMarkdownPreview()
    {
        if (MarkdownPreviewHost == null) return;
        MarkdownPreviewHost.Content = MarkdownService.RenderToElement(
            NoteBodyBox.Text,
            onTaskToggled: (taskIdx, isChecked) => ToggleTaskInMarkdownSource(taskIdx, isChecked),
            attachmentLoader: key => LoadVaultAttachmentBytes(key));
    }

    private byte[]? LoadVaultAttachmentBytes(string key)
    {
        if (_session == null || string.IsNullOrWhiteSpace(key)) return null;
        try
        {
            IndexItem? item = null;
            if (Guid.TryParse(key, out var guid))
                item = _session.Index.Items.FirstOrDefault(i => i.Id == guid && !i.IsTrash);
            if (item == null)
                item = _session.Index.Items.FirstOrDefault(i => !i.IsTrash && string.Equals(i.Name, key, StringComparison.OrdinalIgnoreCase));
            if (item == null || string.IsNullOrEmpty(item.ObjectId)) return null;

            string path = VaultStorage.GetObjectPath(_session.VaultPath, item.ObjectId, isTrash: false);
            if (!File.Exists(path)) return null;

            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var output = new MemoryStream();
            AppLock.Services.Vault.Crypto.FileObjectReader.DecryptAll(input, output, _session.FekWrapKey, item.Size);
            return output.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private void ToggleTaskInMarkdownSource(int targetTaskIndex, bool isChecked)
    {
        if (_loadingEditor || _activeNote == null) return;
        string text = NoteBodyBox.Text ?? string.Empty;
        var matches = System.Text.RegularExpressions.Regex.Matches(
            text,
            @"(?m)^(\s*(?:[-*+]|\d+\.)\s+\[)([ xX])(\])");
        if (targetTaskIndex < 0 || targetTaskIndex >= matches.Count) return;

        var m = matches[targetTaskIndex];
        string replacement = isChecked ? "x" : " ";
        if (string.Equals(m.Groups[2].Value, replacement, StringComparison.OrdinalIgnoreCase)) return;

        string updated = text.Substring(0, m.Groups[2].Index) + replacement + text.Substring(m.Groups[2].Index + 1);
        _loadingEditor = true;
        try
        {
            int caret = NoteBodyBox.SelectionStart;
            NoteBodyBox.Text = updated;
            NoteBodyBox.SelectionStart = Math.Min(caret, updated.Length);
        }
        finally
        {
            _loadingEditor = false;
        }
        MarkDirtyAndScheduleSave();
    }

    private void EditorMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not string mode) return;
        _editorMode = mode;
        ModeEditBtn.IsChecked = mode == "edit";
        ModeAutoBtn.IsChecked = mode == "auto";
        ModeSplitBtn.IsChecked = mode == "split";
        ModePreviewBtn.IsChecked = mode == "preview";

        switch (mode)
        {
            case "preview":
                EditCol.Width = new GridLength(0);
                NoteBodyBox.Visibility = Visibility.Collapsed;
                NoteRichBox.Visibility = Visibility.Collapsed;
                PreviewCol.Width = new GridLength(1, GridUnitType.Star);
                PreviewPane.BorderThickness = new Thickness(0);
                PreviewPane.Visibility = Visibility.Visible;
                UpdateMarkdownPreview();
                break;
            case "auto":
                EditCol.Width = new GridLength(1, GridUnitType.Star);
                NoteBodyBox.Visibility = Visibility.Collapsed;
                NoteRichBox.Visibility = Visibility.Visible;
                PreviewCol.Width = new GridLength(0);
                PreviewPane.Visibility = Visibility.Collapsed;
                LoadMarkdownIntoRichBox(NoteBodyBox.Text ?? string.Empty);
                NoteRichBox.Focus(FocusState.Programmatic);
                UpdateActiveStyleIndicators();
                break;
            case "split":
                EditCol.Width = new GridLength(1, GridUnitType.Star);
                NoteBodyBox.Visibility = Visibility.Visible;
                NoteRichBox.Visibility = Visibility.Collapsed;
                PreviewCol.Width = new GridLength(1, GridUnitType.Star);
                PreviewPane.BorderThickness = new Thickness(1, 0, 0, 0);
                PreviewPane.Visibility = Visibility.Visible;
                EnsureEditorScrollViewerHooked();
                UpdateMarkdownPreview();
                break;
            default:
                EditCol.Width = new GridLength(1, GridUnitType.Star);
                NoteBodyBox.Visibility = Visibility.Visible;
                NoteRichBox.Visibility = Visibility.Collapsed;
                PreviewCol.Width = new GridLength(0);
                PreviewPane.Visibility = Visibility.Collapsed;
                break;
        }
    }

    private void LoadMarkdownIntoRichBox(string markdown)
    {
        if (NoteRichBox == null) return;
        _syncingRichBox = true;
        try
        {
            string rtf = BuildThemeAwareRtf(markdown);
            NoteRichBox.Document.SetText(Microsoft.UI.Text.TextSetOptions.FormatRtf, rtf);
        }
        catch
        {
            NoteRichBox.Document.SetText(Microsoft.UI.Text.TextSetOptions.None, markdown ?? string.Empty);
        }
        finally
        {
            _syncingRichBox = false;
        }
    }

    private static string BuildThemeAwareRtf(string input)
    {
        // WinUI TextBox uses standalone '\r' for line breaks; MarkdownToRtf only converts \r\n and \n.
        string normalized = (input ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
        // Render checklists visually using Window Island's ○ / ✔ markers
        normalized = System.Text.RegularExpressions.Regex.Replace(normalized, @"(?m)^(\s*)[-*+]\s+\[ \]\s*", "$1\u25CB ");
        normalized = System.Text.RegularExpressions.Regex.Replace(normalized, @"(?m)^(\s*)[-*+]\s+\[[xX]\]\s*", "$1\u2714 ");
        string rtf = AppLock.WindowIsland.Host.WindowIslandWindow.MarkdownToRtf(normalized);
        // Adapt default text color to current theme (Light vs Dark)
        bool isLight = Application.Current?.RequestedTheme == ApplicationTheme.Light;
        if (isLight && !string.IsNullOrEmpty(rtf))
        {
            rtf = rtf.Replace(@"\red255\green255\blue255;", @"\red24\green24\blue24;");
        }
        return rtf;
    }

    private string ReadRichBoxAsMarkdown()
    {
        if (NoteRichBox == null) return string.Empty;
        NoteRichBox.Document.GetText(Microsoft.UI.Text.TextGetOptions.None, out string plain);
        if (string.IsNullOrWhiteSpace(plain)) return string.Empty;

        // Convert basic inline formatting (including highlight color!) back to Markdown cleanly.
        var sb = new System.Text.StringBuilder();
        var doc = NoteRichBox.Document;
        string rawPlain = plain.TrimEnd('\r');
        int len = rawPlain.Length;
        bool inBold = false, inItalic = false, inUnderline = false, inStrike = false;
        string? activeHighlightHex = null;

        int i = 0;
        while (i < len)
        {
            char ch = rawPlain[i];
            if (ch == '\r')
            {
                if (activeHighlightHex != null) { sb.Append("</mark>"); activeHighlightHex = null; }
                if (inStrike) { sb.Append("~~"); inStrike = false; }
                if (inUnderline) { sb.Append("</u>"); inUnderline = false; }
                if (inItalic) { sb.Append("*"); inItalic = false; }
                if (inBold) { sb.Append("**"); inBold = false; }
                sb.Append('\n');
                i++;
                continue;
            }

            var range = doc.GetRange(i, i + 1);
            var fmt = range.CharacterFormat;
            bool b = fmt.Bold == Microsoft.UI.Text.FormatEffect.On;
            bool it = fmt.Italic == Microsoft.UI.Text.FormatEffect.On;
            bool u = fmt.Underline != Microsoft.UI.Text.UnderlineType.None && fmt.Underline != Microsoft.UI.Text.UnderlineType.Undefined;
            bool st = fmt.Strikethrough == Microsoft.UI.Text.FormatEffect.On;
            var bg = fmt.BackgroundColor;
            string? hex = (bg.A > 0 && !(bg.R == 0 && bg.G == 0 && bg.B == 0))
                ? $"#{bg.R:X2}{bg.G:X2}{bg.B:X2}"
                : null;

            // Close ended styles
            if (activeHighlightHex != null && !string.Equals(activeHighlightHex, hex, StringComparison.OrdinalIgnoreCase))
            { sb.Append("</mark>"); activeHighlightHex = null; }
            if (inStrike && !st) { sb.Append("~~"); inStrike = false; }
            if (inUnderline && !u) { sb.Append("</u>"); inUnderline = false; }
            if (inItalic && !it) { sb.Append("*"); inItalic = false; }
            if (inBold && !b) { sb.Append("**"); inBold = false; }

            // Open newly started styles
            if (!inBold && b) { sb.Append("**"); inBold = true; }
            if (!inItalic && it) { sb.Append("*"); inItalic = true; }
            if (!inUnderline && u) { sb.Append("<u>"); inUnderline = true; }
            if (!inStrike && st) { sb.Append("~~"); inStrike = true; }
            if (activeHighlightHex == null && hex != null)
            { sb.Append($"<mark bg=\"{hex}\">"); activeHighlightHex = hex; }

            sb.Append(ch);
            i++;
        }

        if (activeHighlightHex != null) sb.Append("</mark>");
        if (inStrike) sb.Append("~~");
        if (inUnderline) sb.Append("</u>");
        if (inItalic) sb.Append("*");
        if (inBold) sb.Append("**");

        string md = sb.ToString();
        md = System.Text.RegularExpressions.Regex.Replace(md, @"(?m)^(\s*)(?:\u25CB|\u2610)\s*", "$1- [ ] ");
        md = System.Text.RegularExpressions.Regex.Replace(md, @"(?m)^(\s*)(?:\u2714|\u25CF|\u2611)\s*", "$1- [x] ");
        return md;
    }

    private void NoteRichBox_TextChanged(object sender, RoutedEventArgs e)
    {
        if (_loadingEditor || _syncingRichBox || _activeNote == null) return;
        _syncingRichBox = true;
        try
        {
            string md = ReadRichBoxAsMarkdown();
            NoteBodyBox.Text = md;
        }
        finally
        {
            _syncingRichBox = false;
        }
        if (NormalizeLineEndings(NoteTitleBox.Text) == _loadedTitle &&
            NormalizeLineEndings(NoteBodyBox.Text) == _loadedBody)
            return;
        MarkDirtyAndScheduleSave();
    }

    private void NoteRichBox_SelectionChanged(object sender, RoutedEventArgs e)
    {
        if (_editorMode == "auto") UpdateActiveStyleIndicators();
    }

    private void NoteRichBox_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (_editorMode != "auto" || NoteRichBox == null || _activeNote == null) return;
        ToggleRichChecklistAtCaret();
    }

    private void ToggleRichChecklistAtCaret()
    {
        if (NoteRichBox == null) return;
        var sel = NoteRichBox.Document.Selection;
        if (sel.Length > 0) return;

        var range = sel.GetClone();
        range.Expand(Microsoft.UI.Text.TextRangeUnit.Paragraph);
        range.GetText(Microsoft.UI.Text.TextGetOptions.None, out string lineText);

        string trimmed = lineText.TrimStart();
        int indentLen = lineText.Length - trimmed.Length;
        int caretPos = sel.StartPosition;
        int paraStart = range.StartPosition;

        // Tapped on or near the circle/checkmark at the start of the checklist item (matching Window Island Note tab)
        if (caretPos <= paraStart + indentLen + 2 && IsRichChecklistPrefix(trimmed))
        {
            ToggleRichChecklistLine(range, lineText);
            int markerEnd = paraStart + indentLen + 2;
            sel.SetRange(markerEnd, markerEnd);
        }
    }

    private void NoteRichBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter || NoteRichBox == null) return;
        bool ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        bool shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        bool alt = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

        var sel = NoteRichBox.Document.Selection;

        if (ctrl && !shift && !alt)
        {
            var lineRange = sel.GetClone();
            lineRange.Expand(Microsoft.UI.Text.TextRangeUnit.Paragraph);
            lineRange.GetText(Microsoft.UI.Text.TextGetOptions.None, out string lineText);
            if (IsRichChecklistPrefix(lineText.TrimStart()))
            {
                e.Handled = true;
                ToggleRichChecklistLine(lineRange, lineText);
            }
            return;
        }

        if (ctrl || shift || alt || sel.Length > 0) return;

        var para = sel.GetClone();
        para.Expand(Microsoft.UI.Text.TextRangeUnit.Paragraph);
        para.GetText(Microsoft.UI.Text.TextGetOptions.None, out string pText);
        string trimmed = pText.TrimStart();
        int indentLen = pText.Length - trimmed.Length;
        string indent = pText.Substring(0, indentLen);
        string body = trimmed.TrimEnd('\r', '\n');

        if (body == "\u25CB" || body == "\u25CB " || body == "\u2714" || body == "\u2714 " || body == "\u25CF" || body == "\u2610" || body == "\u2611")
        {
            e.Handled = true;
            // Double enter exits checklist mode cleanly
            string trail = pText.EndsWith('\r') ? "\r" : string.Empty;
            int startPos = para.StartPosition;
            para.SetText(Microsoft.UI.Text.TextSetOptions.None, trail);
            sel.SetRange(startPos, startPos);
            UpdateActiveStyleIndicators();
            return;
        }

        if (IsRichChecklistPrefix(body))
        {
            e.Handled = true;
            int caret = sel.StartPosition;
            string insert = "\r" + indent + "\u25CB ";
            sel.SetText(Microsoft.UI.Text.TextSetOptions.None, insert);
            int nextPos = caret + insert.Length;
            sel.SetRange(nextPos, nextPos);
            sel.CharacterFormat.Strikethrough = Microsoft.UI.Text.FormatEffect.Off;
            UpdateActiveStyleIndicators();
        }
    }

    private void NoteRichBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        bool ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (!ctrl) return;

        if (e.Key == VirtualKey.B) { e.Handled = true; ApplyRichToggle("bold"); }
        else if (e.Key == VirtualKey.I) { e.Handled = true; ApplyRichToggle("italic"); }
        else if (e.Key == VirtualKey.U) { e.Handled = true; ApplyRichToggle("underline"); }
    }

    private static bool IsRichChecklistPrefix(string trimmed) =>
        trimmed.StartsWith("\u25CB ") || trimmed.StartsWith("\u2714 ") || trimmed.StartsWith("\u25CF ") ||
        trimmed.StartsWith("\u2610 ") || trimmed.StartsWith("\u2611 ");

    private void ToggleRichChecklistLine(Microsoft.UI.Text.ITextRange range, string lineText)
    {
        if (NoteRichBox == null) return;
        string trimmed = lineText.TrimStart();
        int indentLen = lineText.Length - trimmed.Length;
        string indent = lineText.Substring(0, indentLen);
        string body = trimmed.TrimEnd('\r', '\n');
        string trailingBreak = trimmed.Substring(body.Length);
        bool isLight = Application.Current?.RequestedTheme == ApplicationTheme.Light;
        var normalFg = isLight ? Windows.UI.Color.FromArgb(255, 24, 24, 24) : Windows.UI.Color.FromArgb(255, 240, 240, 240);
        var mutedFg = isLight ? Windows.UI.Color.FromArgb(160, 80, 80, 80) : Windows.UI.Color.FromArgb(160, 200, 200, 200);
        var accent = Windows.UI.Color.FromArgb(255, 76, 175, 80);

        if (body.StartsWith("\u25CB ") || body.StartsWith("\u2610 "))
        {
            string content = body.Length > 2 ? body.Substring(2) : string.Empty;
            range.SetText(Microsoft.UI.Text.TextSetOptions.None, indent + "\u2714 " + content + trailingBreak);
            var markerRange = NoteRichBox.Document.GetRange(range.StartPosition + indentLen, range.StartPosition + indentLen + 1);
            markerRange.CharacterFormat.ForegroundColor = accent;
            markerRange.CharacterFormat.Strikethrough = Microsoft.UI.Text.FormatEffect.Off;
            if (content.Length > 0)
            {
                int ts = range.StartPosition + indentLen + 2;
                var tr = NoteRichBox.Document.GetRange(ts, ts + content.Length);
                tr.CharacterFormat.Strikethrough = Microsoft.UI.Text.FormatEffect.On;
                tr.CharacterFormat.ForegroundColor = mutedFg;
            }
        }
        else if (body.StartsWith("\u2714 ") || body.StartsWith("\u25CF ") || body.StartsWith("\u2611 "))
        {
            string content = body.Length > 2 ? body.Substring(2) : string.Empty;
            range.SetText(Microsoft.UI.Text.TextSetOptions.None, indent + "\u25CB " + content + trailingBreak);
            var markerRange = NoteRichBox.Document.GetRange(range.StartPosition + indentLen, range.StartPosition + indentLen + 1);
            markerRange.CharacterFormat.ForegroundColor = mutedFg;
            markerRange.CharacterFormat.Strikethrough = Microsoft.UI.Text.FormatEffect.Off;
            if (content.Length > 0)
            {
                int ts = range.StartPosition + indentLen + 2;
                var tr = NoteRichBox.Document.GetRange(ts, ts + content.Length);
                tr.CharacterFormat.Strikethrough = Microsoft.UI.Text.FormatEffect.Off;
                tr.CharacterFormat.ForegroundColor = normalFg;
            }
        }
        else
        {
            range.SetText(Microsoft.UI.Text.TextSetOptions.None, indent + "\u25CB " + body + trailingBreak);
            var markerRange = NoteRichBox.Document.GetRange(range.StartPosition + indentLen, range.StartPosition + indentLen + 1);
            markerRange.CharacterFormat.ForegroundColor = mutedFg;
            markerRange.CharacterFormat.Strikethrough = Microsoft.UI.Text.FormatEffect.Off;
        }
        UpdateActiveStyleIndicators();
    }

    private void ApplyRichToggle(string style)
    {
        if (NoteRichBox == null) return;
        var sel = NoteRichBox.Document.Selection;
        var fmt = sel.CharacterFormat;
        switch (style)
        {
            case "bold":
                fmt.Bold = fmt.Bold == Microsoft.UI.Text.FormatEffect.On
                    ? Microsoft.UI.Text.FormatEffect.Off
                    : Microsoft.UI.Text.FormatEffect.On;
                break;
            case "italic":
                fmt.Italic = fmt.Italic == Microsoft.UI.Text.FormatEffect.On
                    ? Microsoft.UI.Text.FormatEffect.Off
                    : Microsoft.UI.Text.FormatEffect.On;
                break;
            case "underline":
                fmt.Underline = fmt.Underline == Microsoft.UI.Text.UnderlineType.Single
                    ? Microsoft.UI.Text.UnderlineType.None
                    : Microsoft.UI.Text.UnderlineType.Single;
                break;
            case "strike":
                fmt.Strikethrough = fmt.Strikethrough == Microsoft.UI.Text.FormatEffect.On
                    ? Microsoft.UI.Text.FormatEffect.Off
                    : Microsoft.UI.Text.FormatEffect.On;
                break;
        }
        NoteRichBox.Focus(FocusState.Programmatic);
        UpdateActiveStyleIndicators();
    }

    private void NoteBodyBox_SelectionChanged(object sender, RoutedEventArgs e)
    {
        UpdateActiveStyleIndicators();
    }

    private void UpdateActiveStyleIndicators()
    {
        if (FmtBoldBtn == null || NoteBodyBox == null) return;

        if (_editorMode == "auto" && NoteRichBox != null)
        {
            var sel = NoteRichBox.Document.Selection;
            var fmt = sel.CharacterFormat;
            var pfmt = sel.ParagraphFormat;
            FmtBoldBtn.IsChecked = fmt.Bold == Microsoft.UI.Text.FormatEffect.On;
            FmtItalicBtn.IsChecked = fmt.Italic == Microsoft.UI.Text.FormatEffect.On;
            FmtUnderlineBtn.IsChecked = fmt.Underline != Microsoft.UI.Text.UnderlineType.None && fmt.Underline != Microsoft.UI.Text.UnderlineType.Undefined;
            FmtStrikeBtn.IsChecked = fmt.Strikethrough == Microsoft.UI.Text.FormatEffect.On;
            FmtBulletBtn.IsChecked = pfmt.ListType == Microsoft.UI.Text.MarkerType.Bullet;
            FmtNumberedBtn.IsChecked = pfmt.ListType == Microsoft.UI.Text.MarkerType.Arabic;
            var bg = fmt.BackgroundColor;
            FmtHighlightBtn.IsChecked = bg.A > 0 && !(bg.R == 0 && bg.G == 0 && bg.B == 0);
            try
            {
                var lineRange = sel.GetClone();
                lineRange.Expand(Microsoft.UI.Text.TextRangeUnit.Paragraph);
                lineRange.GetText(Microsoft.UI.Text.TextGetOptions.None, out string pText);
                FmtChecklistBtn.IsChecked = IsRichChecklistPrefix(pText.TrimStart());
            }
            catch
            {
                FmtChecklistBtn.IsChecked = false;
            }
            FmtCodeBtn.IsChecked = false;
            return;
        }

        string text = NoteBodyBox.Text ?? string.Empty;
        int start = Math.Clamp(NoteBodyBox.SelectionStart, 0, text.Length);
        int len = Math.Clamp(NoteBodyBox.SelectionLength, 0, text.Length - start);
        string selected = len > 0 ? text.Substring(start, len) : string.Empty;

        bool IsWrapped(string open, string close)
        {
            if (len > 0 && selected.StartsWith(open, StringComparison.OrdinalIgnoreCase) &&
                selected.EndsWith(close, StringComparison.OrdinalIgnoreCase) &&
                selected.Length >= open.Length + close.Length)
                return true;

            bool before = start >= open.Length &&
                          string.Equals(text.Substring(start - open.Length, open.Length), open, StringComparison.OrdinalIgnoreCase);
            bool after = start + len + close.Length <= text.Length &&
                         string.Equals(text.Substring(start + len, close.Length), close, StringComparison.OrdinalIgnoreCase);
            return before && after;
        }

        bool isBoldItalic = IsWrapped("***", "***");
        bool isBold = isBoldItalic || IsWrapped("**", "**");
        bool isItalic = isBoldItalic || (IsWrapped("*", "*") && !IsWrapped("**", "**"));

        FmtBoldBtn.IsChecked = isBold;
        FmtItalicBtn.IsChecked = isItalic;
        FmtUnderlineBtn.IsChecked = IsWrapped("<u>", "</u>");
        FmtStrikeBtn.IsChecked = IsWrapped("~~", "~~");
        FmtCodeBtn.IsChecked = IsWrapped("`", "`");

        // Current line list indicators
        var (lines, _, first, _, _, _, _) = GetBodyLineSelection();
        string curLine = first >= 0 && first < lines.Length ? lines[first] : string.Empty;
        bool isChecklist = System.Text.RegularExpressions.Regex.IsMatch(curLine, @"^\s*[-*+]\s+\[[ xX]\]");
        bool isBullet = !isChecklist && System.Text.RegularExpressions.Regex.IsMatch(curLine, @"^\s*[-*+]\s+");
        bool isNumbered = System.Text.RegularExpressions.Regex.IsMatch(curLine, @"^\s*\d+[.)]\s+");

        FmtChecklistBtn.IsChecked = isChecklist;
        FmtBulletBtn.IsChecked = isBullet;
        FmtNumberedBtn.IsChecked = isNumbered;

        // Detect <mark ...> highlight around cursor/selection in Edit/Split mode
        bool inMark = false;
        if (len > 0 && System.Text.RegularExpressions.Regex.IsMatch(selected, @"^<mark(?:\s+bg=[""']#[0-9a-fA-F]{6}[""'])?[^>]*>.*</mark>$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline))
        {
            inMark = true;
        }
        else
        {
            int lastOpen = text.LastIndexOf("<mark", start, StringComparison.OrdinalIgnoreCase);
            if (lastOpen >= 0)
            {
                int lastCloseBefore = text.LastIndexOf("</mark>", start, StringComparison.OrdinalIgnoreCase);
                int nextClose = text.IndexOf("</mark>", start, StringComparison.OrdinalIgnoreCase);
                if (lastOpen > lastCloseBefore && nextClose >= start)
                    inMark = true;
            }
        }
        FmtHighlightBtn.IsChecked = inMark;
    }

    private void WrapSelection(string prefix, string suffix, string placeholder)
    {
        int start = NoteBodyBox.SelectionStart;
        int len = NoteBodyBox.SelectionLength;
        string text = NoteBodyBox.Text ?? string.Empty;

        // Toggle off if already wrapped right around selection
        if (start >= prefix.Length && start + len + suffix.Length <= text.Length &&
            string.Equals(text.Substring(start - prefix.Length, prefix.Length), prefix, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(text.Substring(start + len, suffix.Length), suffix, StringComparison.OrdinalIgnoreCase))
        {
            string inner = text.Substring(start, len);
            NoteBodyBox.Text = text.Substring(0, start - prefix.Length) + inner + text.Substring(start + len + suffix.Length);
            NoteBodyBox.Focus(FocusState.Programmatic);
            NoteBodyBox.SelectionStart = start - prefix.Length;
            NoteBodyBox.SelectionLength = inner.Length;
            UpdateActiveStyleIndicators();
            return;
        }

        string selected = len > 0 ? text.Substring(start, len) : placeholder;
        string replacement = prefix + selected + suffix;
        NoteBodyBox.Text = text.Substring(0, start) + replacement + text.Substring(start + len);
        NoteBodyBox.Focus(FocusState.Programmatic);
        NoteBodyBox.SelectionStart = start + prefix.Length;
        NoteBodyBox.SelectionLength = selected.Length;
        UpdateActiveStyleIndicators();
    }

    private void ToggleListPrefix(string mode)
    {
        var (lines, starts, first, last, origStart, origEnd, sep) = GetBodyLineSelection();
        if (first < 0 || last >= lines.Length) return;

        bool Matches(string l) => mode switch
        {
            "checklist" => System.Text.RegularExpressions.Regex.IsMatch(l, @"^\s*[-*+]\s+\[[ xX]\]\s*"),
            "numbered" => System.Text.RegularExpressions.Regex.IsMatch(l, @"^\s*\d+[.)]\s+"),
            _ => System.Text.RegularExpressions.Regex.IsMatch(l, @"^\s*[-*+]\s+") &&
                 !System.Text.RegularExpressions.Regex.IsMatch(l, @"^\s*[-*+]\s+\[[ xX]\]")
        };

        string StripAnyListPrefix(string l)
        {
            var m = System.Text.RegularExpressions.Regex.Match(l, @"^(\s*)(?:[-*+]\s+\[[ xX]\]\s*|\d+[.)]\s+|[-*+]\s+)");
            return m.Success ? m.Groups[1].Value + l.Substring(m.Length) : l;
        }

        bool allMatch = true;
        for (int i = first; i <= last; i++)
        {
            if (!Matches(lines[i])) { allMatch = false; break; }
        }

        int firstDelta = 0;
        int totalDelta = 0;
        int num = 1;
        for (int i = first; i <= last; i++)
        {
            string oldLine = lines[i];
            string newLine;
            if (allMatch)
            {
                newLine = StripAnyListPrefix(oldLine);
            }
            else
            {
                string stripped = StripAnyListPrefix(oldLine);
                int indentLen = stripped.Length - stripped.TrimStart(' ', '\t').Length;
                string indent = stripped.Substring(0, indentLen);
                string rest = stripped.Substring(indentLen);
                string prefix = mode switch
                {
                    "checklist" => "- [ ] ",
                    "numbered" => $"{num++}. ",
                    _ => "- "
                };
                newLine = indent + prefix + rest;
            }
            lines[i] = newLine;
            int d = newLine.Length - oldLine.Length;
            if (i == first) firstDelta = d;
            totalDelta += d;
        }

        int newStart = Math.Max(starts[first], origStart + firstDelta);
        int newEnd = Math.Max(newStart, origEnd + totalDelta);
        ApplyBodyLines(lines, sep, newStart, newEnd);
        NoteBodyBox.Focus(FocusState.Programmatic);
        UpdateActiveStyleIndicators();
    }

    private void FmtBold_Click(object sender, RoutedEventArgs e)
    {
        if (_editorMode == "auto") { ApplyRichToggle("bold"); return; }
        WrapSelection("**", "**", "bold text");
    }
    private void FmtItalic_Click(object sender, RoutedEventArgs e)
    {
        if (_editorMode == "auto") { ApplyRichToggle("italic"); return; }
        WrapSelection("*", "*", "italic text");
    }
    private void FmtUnderline_Click(object sender, RoutedEventArgs e)
    {
        if (_editorMode == "auto") { ApplyRichToggle("underline"); return; }
        WrapSelection("<u>", "</u>", "underlined text");
    }
    private void FmtStrike_Click(object sender, RoutedEventArgs e)
    {
        if (_editorMode == "auto") { ApplyRichToggle("strike"); return; }
        WrapSelection("~~", "~~", "strikethrough text");
    }
    private void FmtCode_Click(object sender, RoutedEventArgs e) => WrapSelection("`", "`", "code");
    private void FmtLink_Click(object sender, RoutedEventArgs e) => WrapSelection("[", "](https://)", "link text");
    private void FmtBulletList_Click(object sender, RoutedEventArgs e)
    {
        if (_editorMode == "auto" && NoteRichBox != null)
        {
            var pf = NoteRichBox.Document.Selection.ParagraphFormat;
            pf.ListType = pf.ListType == Microsoft.UI.Text.MarkerType.Bullet
                ? Microsoft.UI.Text.MarkerType.None
                : Microsoft.UI.Text.MarkerType.Bullet;
            NoteRichBox.Focus(FocusState.Programmatic);
            UpdateActiveStyleIndicators();
            return;
        }
        ToggleListPrefix("bullet");
    }
    private void FmtNumberedList_Click(object sender, RoutedEventArgs e)
    {
        if (_editorMode == "auto" && NoteRichBox != null)
        {
            var pf = NoteRichBox.Document.Selection.ParagraphFormat;
            if (pf.ListType == Microsoft.UI.Text.MarkerType.Arabic)
            {
                pf.ListType = Microsoft.UI.Text.MarkerType.None;
            }
            else
            {
                pf.ListType = Microsoft.UI.Text.MarkerType.Arabic;
                pf.ListStart = 1;
                pf.ListStyle = Microsoft.UI.Text.MarkerStyle.Period;
            }
            NoteRichBox.Focus(FocusState.Programmatic);
            UpdateActiveStyleIndicators();
            return;
        }
        ToggleListPrefix("numbered");
    }
    private void FmtChecklist_Click(object sender, RoutedEventArgs e)
    {
        if (_editorMode == "auto" && NoteRichBox != null)
        {
            var sel = NoteRichBox.Document.Selection;
            int origStart = sel.StartPosition;
            int origEnd = sel.EndPosition;
            var para = sel.GetClone();
            para.Expand(Microsoft.UI.Text.TextRangeUnit.Paragraph);
            para.GetText(Microsoft.UI.Text.TextGetOptions.None, out string pText);
            int pStart = para.StartPosition;
            string trimmed = pText.TrimStart();
            int indentLen = pText.Length - trimmed.Length;
            if (IsRichChecklistPrefix(trimmed))
            {
                string body = trimmed.Substring(2);
                para.SetText(Microsoft.UI.Text.TextSetOptions.None, pText.Substring(0, indentLen) + body);
                para.CharacterFormat.Strikethrough = Microsoft.UI.Text.FormatEffect.Off;
                int newPos = Math.Max(pStart + indentLen, origStart - 2);
                sel.SetRange(newPos, Math.Max(newPos, origEnd - 2));
            }
            else
            {
                var insertAt = NoteRichBox.Document.GetRange(pStart + indentLen, pStart + indentLen);
                insertAt.SetText(Microsoft.UI.Text.TextSetOptions.None, "\u25CB ");
                sel.SetRange(origStart + 2, origEnd + 2);
            }
            NoteRichBox.Focus(FocusState.Programmatic);
            UpdateActiveStyleIndicators();
            return;
        }
        ToggleListPrefix("checklist");
    }

    private void FmtHighlightToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_editorMode == "auto" && NoteRichBox != null)
        {
            var sel = NoteRichBox.Document.Selection;
            var bg = sel.CharacterFormat.BackgroundColor;
            bool isHighlighted = bg.A > 0 && !(bg.R == 0 && bg.G == 0 && bg.B == 0);
            if (isHighlighted)
            {
                ClearRichSelectionHighlight(sel);
            }
            else
            {
                ApplyHighlightHex(_activeHighlightHex);
            }
            NoteRichBox.Focus(FocusState.Programmatic);
            UpdateActiveStyleIndicators();
            return;
        }

        // Edit/Split mode toggle
        if (FmtHighlightBtn.IsChecked == false)
            FmtRemoveHighlight_Click(sender, e);
        else
            WrapSelection($"<mark bg=\"{_activeHighlightHex}\">", "</mark>", "highlighted text");
        NoteBodyBox.Focus(FocusState.Programmatic);
        UpdateActiveStyleIndicators();
    }

    private void ClearRichSelectionHighlight(Microsoft.UI.Text.ITextSelection sel)
    {
        if (NoteRichBox == null) return;
        if (sel.Length == 0)
        {
            var fmt = sel.CharacterFormat;
            var bold = fmt.Bold;
            var italic = fmt.Italic;
            var underline = fmt.Underline;
            var strike = fmt.Strikethrough;
            // Resetting to default format restores CFE_AUTOBACKCOLOR instead of RGB(0,0,0)
            sel.CharacterFormat = NoteRichBox.Document.GetDefaultCharacterFormat();
            fmt = sel.CharacterFormat;
            fmt.Bold = bold;
            fmt.Italic = italic;
            fmt.Underline = underline;
            fmt.Strikethrough = strike;
            return;
        }

        int start = sel.StartPosition;
        int end = sel.EndPosition;
        sel.GetText(Microsoft.UI.Text.TextGetOptions.FormatRtf, out string selRtf);
        if (!string.IsNullOrEmpty(selRtf))
        {
            string stripped = System.Text.RegularExpressions.Regex.Replace(selRtf, @"\\(highlight|cb|chcbpat)\d+\s?", string.Empty);
            sel.SetText(Microsoft.UI.Text.TextSetOptions.FormatRtf, stripped);
            sel.SetRange(start, Math.Min(end, start + sel.StoryLength));
        }
    }

    private void ApplyHighlightHex(string hex)
    {
        _activeHighlightHex = hex;
        string h = hex.TrimStart('#');
        if (h.Length == 6 &&
            byte.TryParse(h[0..2], System.Globalization.NumberStyles.HexNumber, null, out byte r) &&
            byte.TryParse(h[2..4], System.Globalization.NumberStyles.HexNumber, null, out byte g) &&
            byte.TryParse(h[4..6], System.Globalization.NumberStyles.HexNumber, null, out byte b))
        {
            if (FmtHighlightSwatch != null)
                FmtHighlightSwatch.Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255, r, g, b));

            if (_editorMode == "auto" && NoteRichBox != null)
            {
                NoteRichBox.Document.Selection.CharacterFormat.BackgroundColor = Windows.UI.Color.FromArgb(255, r, g, b);
                NoteRichBox.Focus(FocusState.Programmatic);
            }
        }
    }

    private void FmtHighlightColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem item || item.Tag is not string hex) return;
        ApplyHighlightHex(hex);
        if (_editorMode != "auto")
            WrapSelection($"<mark bg=\"{hex}\">", "</mark>", "highlighted text");
        UpdateActiveStyleIndicators();
    }

    private void FmtRemoveHighlight_Click(object sender, RoutedEventArgs e)
    {
        if (_editorMode == "auto" && NoteRichBox != null)
        {
            ClearRichSelectionHighlight(NoteRichBox.Document.Selection);
            NoteRichBox.Focus(FocusState.Programmatic);
            UpdateActiveStyleIndicators();
            return;
        }

        int start = NoteBodyBox.SelectionStart;
        int len = NoteBodyBox.SelectionLength;
        string text = NoteBodyBox.Text ?? string.Empty;

        if (len > 0)
        {
            string selected = text.Substring(start, len);
            string stripped = System.Text.RegularExpressions.Regex.Replace(
                selected,
                @"</?mark(?:\s+bg=[""']#[0-9a-fA-F]{6}[""'])?[^>]*>",
                string.Empty,
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (stripped == selected) return;
            NoteBodyBox.Text = text.Substring(0, start) + stripped + text.Substring(start + len);
            NoteBodyBox.Focus(FocusState.Programmatic);
            NoteBodyBox.SelectionStart = start;
            NoteBodyBox.SelectionLength = stripped.Length;
        }
        else
        {
            // Remove highlight tag surrounding the caret on the current line
            string lineStripped = System.Text.RegularExpressions.Regex.Replace(
                text,
                @"<mark(?:\s+bg=[""']#[0-9a-fA-F]{6}[""'])?[^>]*>(.*?)</mark>",
                "$1",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline);
            if (lineStripped == text) return;
            NoteBodyBox.Text = lineStripped;
            NoteBodyBox.Focus(FocusState.Programmatic);
            NoteBodyBox.SelectionStart = Math.Min(start, lineStripped.Length);
        }
    }

    private bool HandleListEnterContinuation()
    {
        if (NoteBodyBox.SelectionLength > 0) return false;
        var (lines, starts, first, _, origStart, _, sep) = GetBodyLineSelection();
        if (first < 0 || first >= lines.Length) return false;

        string lineFull = lines[first];
        int col = Math.Clamp(origStart - starts[first], 0, lineFull.Length);

        // Checklist item
        var taskMatch = System.Text.RegularExpressions.Regex.Match(lineFull, @"^(\s*)([-*+])\s+\[[ xX]\]\s*(.*)$");
        if (taskMatch.Success)
        {
            string indent = taskMatch.Groups[1].Value;
            string bullet = taskMatch.Groups[2].Value;
            string content = taskMatch.Groups[3].Value;
            var list = lines.ToList();
            if (string.IsNullOrWhiteSpace(content))
            {
                list[first] = string.Empty;
                ApplyBodyLines(list.ToArray(), sep, starts[first], starts[first]);
                return true;
            }
            string before = lineFull.Substring(0, col);
            string after = lineFull.Substring(col);
            string newLine = $"{indent}{bullet} [ ] {after}";
            list[first] = before;
            list.Insert(first + 1, newLine);
            int nextPos = starts[first] + before.Length + 1 + indent.Length + bullet.Length + 5;
            ApplyBodyLines(list.ToArray(), sep, nextPos, nextPos);
            return true;
        }

        // Numbered list item
        var numMatch = System.Text.RegularExpressions.Regex.Match(lineFull, @"^(\s*)(\d+)([.)])\s+(.*)$");
        if (numMatch.Success)
        {
            string indent = numMatch.Groups[1].Value;
            int num = int.Parse(numMatch.Groups[2].Value);
            string punct = numMatch.Groups[3].Value;
            string content = numMatch.Groups[4].Value;
            var list = lines.ToList();
            if (string.IsNullOrWhiteSpace(content))
            {
                list[first] = string.Empty;
                ApplyBodyLines(list.ToArray(), sep, starts[first], starts[first]);
                return true;
            }
            string before = lineFull.Substring(0, col);
            string after = lineFull.Substring(col);
            string prefix = $"{indent}{num + 1}{punct} ";
            list[first] = before;
            list.Insert(first + 1, prefix + after);
            int nextPos = starts[first] + before.Length + 1 + prefix.Length;
            ApplyBodyLines(list.ToArray(), sep, nextPos, nextPos);
            return true;
        }

        // Bullet list item
        var bulletMatch = System.Text.RegularExpressions.Regex.Match(lineFull, @"^(\s*)([-*+])\s+(.*)$");
        if (bulletMatch.Success && col >= bulletMatch.Groups[1].Length + 2)
        {
            string indent = bulletMatch.Groups[1].Value;
            string bullet = bulletMatch.Groups[2].Value;
            string content = bulletMatch.Groups[3].Value;
            var list = lines.ToList();
            if (string.IsNullOrWhiteSpace(content))
            {
                list[first] = string.Empty;
                ApplyBodyLines(list.ToArray(), sep, starts[first], starts[first]);
                return true;
            }
            string before = lineFull.Substring(0, col);
            string after = lineFull.Substring(col);
            string prefix = $"{indent}{bullet} ";
            list[first] = before;
            list.Insert(first + 1, prefix + after);
            int nextPos = starts[first] + before.Length + 1 + prefix.Length;
            ApplyBodyLines(list.ToArray(), sep, nextPos, nextPos);
            return true;
        }

        return false;
    }

    private bool HandleAutoStyleEnterContinuation()
    {
        if (_editorMode != "auto" || NoteBodyBox.SelectionLength > 0) return false;
        var (lines, starts, first, _, origStart, _, sep) = GetBodyLineSelection();
        if (first < 0 || first >= lines.Length) return false;

        string lineFull = lines[first];
        int col = Math.Clamp(origStart - starts[first], 0, lineFull.Length);
        if (col < lineFull.Length) return false;

        // Check unclosed opening inline markers in Auto mode
        var markers = new (string Open, string Close)[]
        {
            ("**", "**"),
            ("~~", "~~"),
            ("<u>", "</u>"),
            ("*", "*"),
            ("`", "`")
        };

        var markOpen = System.Text.RegularExpressions.Regex.Match(lineFull, @"^(<mark\s+bg=[""']#[0-9a-fA-F]{6}[""']>)(.*)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (markOpen.Success && !markOpen.Groups[2].Value.Contains("</mark>", StringComparison.OrdinalIgnoreCase))
        {
            string open = markOpen.Groups[1].Value;
            string body = markOpen.Groups[2].Value;
            var list = lines.ToList();
            if (string.IsNullOrWhiteSpace(body))
            {
                list[first] = string.Empty;
                ApplyBodyLines(list.ToArray(), sep, starts[first], starts[first]);
                return true;
            }
            list[first] = open + body + "</mark>";
            list.Insert(first + 1, open);
            int nextPos = starts[first] + list[first].Length + 1 + open.Length;
            ApplyBodyLines(list.ToArray(), sep, nextPos, nextPos);
            return true;
        }

        foreach (var (open, close) in markers)
        {
            if (!lineFull.StartsWith(open, StringComparison.OrdinalIgnoreCase)) continue;
            string body = lineFull.Substring(open.Length);
            if (open == "*" && lineFull.StartsWith("**", StringComparison.Ordinal)) continue;
            if (body.EndsWith(close, StringComparison.OrdinalIgnoreCase) && body.Length >= close.Length) continue;

            var list = lines.ToList();
            if (string.IsNullOrWhiteSpace(body))
            {
                // Double enter on empty marker -> remove dangling marker and exit style
                list[first] = string.Empty;
                ApplyBodyLines(list.ToArray(), sep, starts[first], starts[first]);
                return true;
            }

            list[first] = open + body + close;
            list.Insert(first + 1, open);
            int nextPos = starts[first] + list[first].Length + 1 + open.Length;
            ApplyBodyLines(list.ToArray(), sep, nextPos, nextPos);
            return true;
        }

        return false;
    }

    private void NoteBodyBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;
        bool ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        bool shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        bool alt = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

        if (ctrl || shift || alt) return;

        if (HandleListEnterContinuation() || HandleAutoStyleEnterContinuation())
        {
            e.Handled = true;
            UpdateActiveStyleIndicators();
        }
    }

    private void MarkDirtyAndScheduleSave()
    {
        _isDirty = true;
        SetSaveStatus("Saving…", isError: false, showChip: true);
        _autosaveTimer?.Stop();
        _autosaveTimer?.Start();
    }

    private async Task SaveActiveNoteAsync()
    {
        if (_notesService == null || _activeNote == null || !_isDirty || _isSaving) return;

        _isSaving = true;
        SetSaveStatus("Saving…", isError: false, showChip: true);

        Guid noteId = _activeNote.Id;
        string title = NoteTitleBox.Text;
        string body = NoteBodyBox.Text;

        try
        {
            var updated = await Task.Run(() => _notesService.UpdateNote(noteId, title, body));
            if (_activeNote?.Id == noteId)
            {
                _activeNote = updated;
                _loadedTitle = NormalizeLineEndings(title);
                _loadedBody = NormalizeLineEndings(body);
                _isDirty = false;
                SetSaveStatus("Saved", isError: false, showChip: true);
            }
            _searchService.SetCachedBody(noteId, body);
            if (!updated.IsSensitive)
                _previewCache[noteId] = MakePreview(body);
            RefreshNoteList(selectNoteId: _activeNote?.Id);
            VaultDataChanged?.Invoke(this, EventArgs.Empty);
        }
        catch
        {
            SetSaveStatus("Unable to save", isError: true, showChip: true);
        }
        finally
        {
            _isSaving = false;
        }
    }

    private async void RetrySaveButton_Click(object sender, RoutedEventArgs e)
    {
        await SaveActiveNoteAsync();
    }

    private async void Editor_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape && !string.IsNullOrEmpty(NoteSearchBox.Text))
        {
            e.Handled = true;
            NoteSearchBox.Text = string.Empty;
            RefreshNoteList();
            return;
        }

        bool ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        bool shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        bool alt = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

        // VS Code editing shortcuts inside the note body editor
        if (ReferenceEquals(sender, NoteBodyBox))
        {
            if ((e.Key == VirtualKey.Up || e.Key == VirtualKey.Down) && ctrl && alt && !shift)
            {
                e.Handled = true;
                ExtendBodySelectionByLine(e.Key == VirtualKey.Up ? -1 : 1);
                return;
            }
            if ((e.Key == VirtualKey.Up || e.Key == VirtualKey.Down) && alt && shift)
            {
                e.Handled = true;
                DuplicateBodyLines(e.Key == VirtualKey.Up ? -1 : 1);
                return;
            }
            if ((e.Key == VirtualKey.Up || e.Key == VirtualKey.Down) && alt)
            {
                e.Handled = true;
                MoveBodyLines(e.Key == VirtualKey.Up ? -1 : 1);
                return;
            }
            if (e.Key == VirtualKey.K && ctrl && shift && !alt)
            {
                e.Handled = true;
                DeleteBodyLines();
                return;
            }
            if (e.Key == VirtualKey.Enter && ctrl && !alt)
            {
                e.Handled = true;
                InsertBodyBlankLine(above: shift);
                return;
            }
            if (e.Key == VirtualKey.Tab && !ctrl && !alt)
            {
                if (shift || NoteBodyBox.SelectedText.Contains('\r') || NoteBodyBox.SelectedText.Contains('\n'))
                {
                    e.Handled = true;
                    IndentBodyLines(outdent: shift);
                    return;
                }
            }
        }

        if (!ctrl) return;

        if (e.Key == VirtualKey.S)
        {
            e.Handled = true;
            _autosaveTimer?.Stop();
            await SaveActiveNoteAsync();
        }
        else if (e.Key == VirtualKey.F)
        {
            e.Handled = true;
            NoteSearchBox.Focus(FocusState.Programmatic);
        }
        else if (e.Key == VirtualKey.N)
        {
            e.Handled = true;
            NewNoteButton_Click(sender, new RoutedEventArgs());
        }
        else if (e.Key == VirtualKey.P && shift && _activeNote != null)
        {
            e.Handled = true;
            PinNoteMenuItem_Click(sender, new RoutedEventArgs());
        }
        else if (ReferenceEquals(sender, NoteBodyBox))
        {
            if (e.Key == VirtualKey.B) { e.Handled = true; WrapSelection("**", "**", "bold text"); }
            else if (e.Key == VirtualKey.I) { e.Handled = true; WrapSelection("*", "*", "italic text"); }
            else if (e.Key == VirtualKey.U) { e.Handled = true; WrapSelection("<u>", "</u>", "underlined text"); }
            else if (e.Key == VirtualKey.K) { e.Handled = true; WrapSelection("[", "](https://)", "link text"); }
        }
    }

    private (string[] Lines, int[] LineStarts, int First, int Last, int OrigStart, int OrigEnd, string Sep) GetBodyLineSelection()
    {
        string raw = NoteBodyBox.Text ?? string.Empty;
        string sep = raw.Contains("\r\n") ? "\r\n" : (raw.Contains('\r') ? "\r" : "\n");
        string normalized = raw.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalized.Split('\n');
        var starts = new int[lines.Length];
        int acc = 0;
        for (int i = 0; i < lines.Length; i++) { starts[i] = acc; acc += lines[i].Length + 1; }

        int MapToNormalized(int pos)
        {
            int p = Math.Clamp(pos, 0, raw.Length);
            if (sep == "\r\n")
            {
                int crlfs = 0;
                for (int i = 0; i < p - 1 && i < raw.Length - 1; i++)
                    if (raw[i] == '\r' && raw[i + 1] == '\n') crlfs++;
                return p - crlfs;
            }
            return p;
        }

        int FindLine(int npos)
        {
            for (int i = 0; i < lines.Length; i++)
                if (npos <= starts[i] + lines[i].Length || i == lines.Length - 1) return i;
            return lines.Length - 1;
        }

        int origStart = MapToNormalized(NoteBodyBox.SelectionStart);
        int origEnd = MapToNormalized(NoteBodyBox.SelectionStart + NoteBodyBox.SelectionLength);
        int first = FindLine(origStart);
        int last = FindLine(origEnd);
        if (origEnd > origStart && last > first && origEnd == starts[last]) last--;
        return (lines, starts, first, last, origStart, origEnd, sep);
    }

    private void ApplyBodyLines(string[] lines, string sep, int selStart, int selEnd)
    {
        string updated = string.Join(sep, lines);
        int ToRawPos(int npos)
        {
            if (sep != "\r\n") return Math.Clamp(npos, 0, updated.Length);
            int before = Math.Clamp(npos, 0, lines.Sum(l => l.Length + 1));
            int rawPos = 0, seen = 0;
            while (rawPos < updated.Length && seen < before)
            {
                if (updated[rawPos] == '\r' && rawPos + 1 < updated.Length && updated[rawPos + 1] == '\n')
                    rawPos += 2;
                else
                    rawPos += 1;
                seen += 1;
            }
            return rawPos;
        }

        NoteBodyBox.Text = updated;
        int rs = ToRawPos(selStart);
        int re = ToRawPos(selEnd);
        NoteBodyBox.SelectionStart = rs;
        NoteBodyBox.SelectionLength = Math.Max(0, re - rs);
    }

    private void MoveBodyLines(int direction)
    {
        var (lines, starts, first, last, origStart, origEnd, sep) = GetBodyLineSelection();
        int neighbor = direction < 0 ? first - 1 : last + 1;
        if (neighbor < 0 || neighbor >= lines.Length) return;

        var list = lines.ToList();
        var block = list.GetRange(first, last - first + 1);
        list.RemoveRange(first, block.Count);
        int insertAt = direction < 0 ? first - 1 : first + 1;
        list.InsertRange(insertAt, block);

        int shift = (direction < 0 ? -1 : 1) * (lines[neighbor].Length + 1);
        ApplyBodyLines(list.ToArray(), sep, Math.Max(0, origStart + shift), Math.Max(0, origEnd + shift));
    }

    private void DuplicateBodyLines(int direction)
    {
        var (lines, _, first, last, origStart, origEnd, sep) = GetBodyLineSelection();
        var list = lines.ToList();
        var block = list.GetRange(first, last - first + 1);
        list.InsertRange(last + 1, block);
        int blockLen = string.Join('\n', block).Length + 1;
        int shift = direction > 0 ? blockLen : 0;
        ApplyBodyLines(list.ToArray(), sep, origStart + shift, origEnd + shift);
    }

    private void ExtendBodySelectionByLine(int direction)
    {
        var (lines, starts, first, last, _, _, sep) = GetBodyLineSelection();
        if (direction < 0)
        {
            int nf = Math.Max(0, first - 1);
            ApplyBodyLines(lines, sep, starts[nf], starts[last] + lines[last].Length);
        }
        else
        {
            int nl = Math.Min(lines.Length - 1, last + 1);
            ApplyBodyLines(lines, sep, starts[first], starts[nl] + lines[nl].Length);
        }
    }

    private void DeleteBodyLines()
    {
        var (lines, starts, first, last, _, _, sep) = GetBodyLineSelection();
        var list = lines.ToList();
        list.RemoveRange(first, last - first + 1);
        if (list.Count == 0) list.Add(string.Empty);
        int targetLine = Math.Min(first, list.Count - 1);
        int newPos = 0;
        for (int i = 0; i < targetLine; i++) newPos += list[i].Length + 1;
        ApplyBodyLines(list.ToArray(), sep, newPos, newPos);
    }

    private void InsertBodyBlankLine(bool above)
    {
        var (lines, _, first, last, _, _, sep) = GetBodyLineSelection();
        var list = lines.ToList();
        int insertAt = above ? first : last + 1;
        list.Insert(insertAt, string.Empty);
        int newPos = 0;
        for (int i = 0; i < insertAt; i++) newPos += list[i].Length + 1;
        ApplyBodyLines(list.ToArray(), sep, newPos, newPos);
    }

    private void IndentBodyLines(bool outdent)
    {
        const string indentUnit = "  ";
        var (lines, starts, first, last, origStart, origEnd, sep) = GetBodyLineSelection();
        int firstDelta = 0, totalDelta = 0;
        for (int i = first; i <= last; i++)
        {
            string l = lines[i];
            int d = 0;
            if (outdent)
            {
                if (l.StartsWith('\t')) { l = l[1..]; d = -1; }
                else if (l.StartsWith(indentUnit)) { l = l[indentUnit.Length..]; d = -indentUnit.Length; }
                else if (l.StartsWith(' ')) { l = l[1..]; d = -1; }
            }
            else
            {
                l = indentUnit + l;
                d = indentUnit.Length;
            }
            lines[i] = l;
            if (i == first) firstDelta = d;
            totalDelta += d;
        }
        ApplyBodyLines(lines, sep, Math.Max(starts[first], origStart + firstDelta), Math.Max(starts[first], origEnd + totalDelta));
    }

    private void CopyNoteMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_activeNote == null) return;
        var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
        dp.SetText(NoteBodyBox.Text ?? string.Empty);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
        SetSaveStatus("Copied", isError: false, showChip: true);
    }

    private async void ExportNoteMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_activeNote == null || sender is not MenuFlyoutItem item || item.Tag is not string format) return;
        await FlushPendingSaveAsync();
        try
        {
            string title = string.IsNullOrWhiteSpace(_activeNote.Title) ? "Untitled note" : _activeNote.Title;
            var picker = new Windows.Storage.Pickers.FileSavePicker();
            picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary;
            picker.SuggestedFileName = AppLock.WindowIsland.Modules.NoteExportService.SanitizeFileName(title);
            if (App.MainWindowInstance != null)
            {
                var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindowInstance);
                WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            }
            switch (format)
            {
                case "md": picker.FileTypeChoices.Add("Markdown", new List<string> { ".md" }); break;
                case "docx": picker.FileTypeChoices.Add("Word Document", new List<string> { ".docx" }); break;
                case "pdf": picker.FileTypeChoices.Add("PDF Document", new List<string> { ".pdf" }); break;
                default: picker.FileTypeChoices.Add("Text File", new List<string> { ".txt" }); break;
            }
            var file = await picker.PickSaveFileAsync();
            if (file == null) return;

            string body = NoteBodyBox.Text ?? string.Empty;
            await Task.Run(() => AppLock.WindowIsland.Modules.NoteExportService.Export(file.Path, format, title, body));
            SetSaveStatus($"Exported .{format}", isError: false, showChip: true);
        }
        catch
        {
            SetSaveStatus("Export failed", isError: true, showChip: true);
        }
    }

    private async void PinNoteMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_notesService == null || _activeNote == null) return;
        await FlushPendingSaveAsync();
        try
        {
            _activeNote = await Task.Run(() => _notesService.SetPinned(_activeNote.Id, !_activeNote.IsPinned));
            UpdateOverflowMenuLabels(_activeNote);
            RefreshNoteList(selectNoteId: _activeNote.Id);
        }
        catch
        {
            SetSaveStatus("Unable to save", isError: true, showChip: true);
        }
    }

    private async void ArchiveNoteMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_notesService == null || _activeNote == null) return;
        await FlushPendingSaveAsync();
        try
        {
            bool targetArchive = !_activeNote.IsArchived;
            await Task.Run(() => _notesService.SetArchived(_activeNote.Id, targetArchive));
            _activeNote = null;
            ShowEmptyEditor();
            RefreshNoteList();
        }
        catch
        {
            SetSaveStatus("Unable to save", isError: true, showChip: true);
        }
    }

    private async void SensitiveNoteMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_notesService == null || _activeNote == null) return;
        await FlushPendingSaveAsync();
        try
        {
            bool next = !_activeNote.IsSensitive;
            _activeNote = await Task.Run(() => _notesService.UpdateMetadata(_activeNote.Id, isSensitive: next));
            UpdateOverflowMenuLabels(_activeNote);
            RefreshNoteList(selectNoteId: _activeNote.Id);
        }
        catch
        {
            SetSaveStatus("Unable to save", isError: true, showChip: true);
        }
    }

    private async void DuplicateNoteMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_notesService == null || _activeNote == null) return;
        await FlushPendingSaveAsync();
        try
        {
            string copyTitle = string.IsNullOrWhiteSpace(_activeNote.Title)
                ? "Untitled note (copy)"
                : $"{_activeNote.Title} (copy)";
            string body = NoteBodyBox.Text ?? string.Empty;
            var tags = _activeNote.Tags.ToList();
            bool isSensitive = _activeNote.IsSensitive;
            var service = _notesService;
            var copy = await Task.Run(() => service.CreateNote(copyTitle, body, tags, isSensitive));
            if (_notesService != service) return;
            if (_session != null) _noteOwnerVaultId[copy.Id] = _session.VaultId;
            _searchService.SetCachedBody(copy.Id, body);
            if (!copy.IsSensitive) _previewCache[copy.Id] = MakePreview(body);
            ShowEditorFor(copy, body);
            RefreshNoteList(selectNoteId: copy.Id);
            VaultDataChanged?.Invoke(this, EventArgs.Empty);
        }
        catch
        {
            SetSaveStatus("Unable to duplicate", isError: true, showChip: true);
        }
    }

    private async void AttachmentsMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_notesService == null || _activeNote == null || _session == null || XamlRoot == null) return;
        await FlushPendingSaveAsync();

        var listPanel = new StackPanel { Spacing = 6 };
        var summaryText = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Opacity = 0.8 };
        ContentDialog? dlgRef = null;

        void RebuildAttachmentList()
        {
            listPanel.Children.Clear();
            var ids = _activeNote!.AttachmentObjectIds;
            summaryText.Text = ids.Count == 0
                ? "No attachments linked to this note yet."
                : $"{ids.Count} encrypted vault file{(ids.Count == 1 ? "" : "s")} linked to this note.";

            foreach (var attachId in ids.ToList())
            {
                Guid capturedId = attachId;
                var model = _session!.Index.Items.FirstOrDefault(i => i.Id == attachId && !i.IsTrash);
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var nameTb = new TextBlock
                {
                    Text = model?.Name ?? "(Missing or trashed file)",
                    FontSize = 12.5,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                Grid.SetColumn(nameTb, 0);
                row.Children.Add(nameTb);

                if (model != null)
                {
                    var previewBtn = new Button
                    {
                        Content = "Preview",
                        FontSize = 11.5,
                        Padding = new Thickness(8, 3, 8, 3),
                        CornerRadius = new CornerRadius(5)
                    };
                    previewBtn.Click += (_, _) =>
                    {
                        dlgRef?.Hide();
                        var win = new SecurePreviewWindow(_session!, model);
                        win.Activate();
                    };
                    Grid.SetColumn(previewBtn, 1);
                    row.Children.Add(previewBtn);
                }

                var removeBtn = new Button
                {
                    Content = "Remove",
                    FontSize = 11.5,
                    Padding = new Thickness(8, 3, 8, 3),
                    CornerRadius = new CornerRadius(5)
                };
                removeBtn.Click += async (_, _) =>
                {
                    _activeNote!.AttachmentObjectIds.Remove(capturedId);
                    _session!.Index.Revision++;
                    _session.Index.Updated = DateTime.UtcNow;
                    await Task.Run(() => VaultStorage.SaveIndex(_session.VaultPath, _session.Index, _session.IndexKey));
                    RebuildAttachmentList();
                    RefreshNoteList(selectNoteId: _activeNote?.Id);
                    VaultDataChanged?.Invoke(this, EventArgs.Empty);
                };
                Grid.SetColumn(removeBtn, 2);
                row.Children.Add(removeBtn);

                listPanel.Children.Add(row);
            }
        }

        RebuildAttachmentList();

        var panel = new StackPanel { Spacing = 10, MinWidth = 360 };
        panel.Children.Add(summaryText);
        panel.Children.Add(new ScrollViewer { Content = listPanel, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        panel.Children.Add(new TextBlock
        {
            Text = "Attachments reuse the vault's existing Files storage and encryption pipeline. Removing unlinks the file from this note (it remains in Files).",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 11,
            Opacity = 0.65
        });

        dlgRef = new ContentDialog
        {
            Title = "Note Attachments",
            Content = panel,
            PrimaryButtonText = "Add file…",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot
        };

        if (await dlgRef.ShowAsync() == ContentDialogResult.Primary)
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            picker.FileTypeFilter.Add("*");
            if (App.MainWindowInstance != null)
            {
                var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindowInstance);
                WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            }
            var file = await picker.PickSingleFileAsync();
            if (file == null) return;

            try
            {
                var beforeIds = _session.Index.Items.Select(i => i.Id).ToHashSet();
                var result = await VaultOperations.AddFileAsync(
                    _session, file.Path, parentId: null, deleteOriginal: false);
                if (!result.Success)
                {
                    SetSaveStatus("Attachment failed", isError: true, showChip: true);
                    return;
                }

                var addedItem = _session.Index.Items.FirstOrDefault(i => !beforeIds.Contains(i.Id));
                if (addedItem != null)
                {
                    _activeNote.AttachmentObjectIds.Add(addedItem.Id);
                    await Task.Run(() => VaultStorage.SaveIndex(_session.VaultPath, _session.Index, _session.IndexKey));
                }
                RefreshNoteList(selectNoteId: _activeNote?.Id);
                VaultDataChanged?.Invoke(this, EventArgs.Empty);
                SetSaveStatus("Attachment added", isError: false, showChip: true);
            }
            catch
            {
                SetSaveStatus("Attachment failed", isError: true, showChip: true);
            }
        }
    }

    private async void DeleteNoteMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_notesService == null || _activeNote == null || XamlRoot == null) return;
        string displayName = string.IsNullOrWhiteSpace(_activeNote.Title)
            ? "this untitled note"
            : $"\"{_activeNote.Title}\"";

        var dlg = new ContentDialog
        {
            Title = "Move note to trash?",
            Content = $"Move {displayName} to the vault trash? You can restore it within your trash retention period.",
            PrimaryButtonText = "Move to trash",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot
        };

        if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;

        try
        {
            Guid deletedId = _activeNote.Id;
            await Task.Run(() => _notesService.DeleteNoteToTrash(deletedId));
            _searchService.Remove(deletedId);
            _previewCache.Remove(deletedId);
            _activeNote = null;
            ShowEmptyEditor();
            RefreshNoteList();
            VaultDataChanged?.Invoke(this, EventArgs.Empty);
        }
        catch
        {
            SetSaveStatus("Unable to delete", isError: true, showChip: true);
        }
    }
}
