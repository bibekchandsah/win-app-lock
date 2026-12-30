using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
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

public sealed class NoteListItemVm
{
    public NoteIndexEntry Entry { get; }
    public Guid Id => Entry.Id;
    public string DisplayTitle => string.IsNullOrWhiteSpace(Entry.Title) ? "Untitled note" : Entry.Title;
    public FontStyle TitleFontStyle => string.IsNullOrWhiteSpace(Entry.Title) ? FontStyle.Italic : FontStyle.Normal;
    public Visibility PinnedVisibility => Entry.IsPinned ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SensitiveVisibility => Entry.IsSensitive ? Visibility.Visible : Visibility.Collapsed;
    public string PreviewText { get; }
    public string UpdatedDisplay => Entry.UpdatedAtUtc.ToLocalTime() is var local && local.Date == DateTime.Today
        ? $"Today, {local:h:mm tt}"
        : local.ToString("MMM d, yyyy");

    public NoteListItemVm(NoteIndexEntry entry, string? cachedPreview)
    {
        Entry = entry;
        if (entry.IsSensitive)
        {
            PreviewText = "Sensitive note";
        }
        else if (!string.IsNullOrWhiteSpace(cachedPreview))
        {
            PreviewText = cachedPreview;
        }
        else
        {
            PreviewText = entry.BodyPlaintextLength > 0 ? $"{entry.BodyPlaintextLength} bytes" : "Empty note";
        }
    }
}

public sealed partial class NotesTab : UserControl
{
    private const int AutosaveDebounceMs = 800;

    private VaultSession? _session;
    private NotesService? _notesService;
    private readonly ObservableCollection<NoteListItemVm> _displayedNotes = new();
    private readonly NotesSearchService _searchService = new();
    private readonly Dictionary<Guid, string> _previewCache = new();
    private NoteIndexEntry? _activeNote;
    private string _activeFilter = "all";
    private string? _selectedTag;
    private string _sortOrder = "updated";
    private bool _loadingEditor;
    private bool _isDirty;
    private bool _isSaving;
    private string _editorMode = "edit";
    private DispatcherTimer? _autosaveTimer;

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
    }

    public void AttachSession(VaultSession session)
    {
        _session = session;
        _notesService = new NotesService(session);
        _searchService.Clear();
        _previewCache.Clear();
        _selectedTag = null;
        _activeNote = null;
        ShowEmptyEditor();
        RefreshNoteList();
    }

    public void ClearSession()
    {
        _autosaveTimer?.Stop();
        _searchService.Clear();
        _previewCache.Clear();
        _selectedTag = null;
        _activeNote = null;
        _session = null;
        _notesService = null;
        _displayedNotes.Clear();
        SidebarTagsPanel.Children.Clear();
        TagsSectionHeader.Visibility = Visibility.Collapsed;
        ShowEmptyEditor();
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
        SidebarTagsPanel.Children.Clear();

        var tagCounts = all
            .Where(n => !n.IsArchived)
            .SelectMany(n => n.Tags)
            .GroupBy(t => t, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Tag: g.First(), Count: g.Count()))
            .OrderBy(t => t.Tag, StringComparer.OrdinalIgnoreCase)
            .ToList();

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
            btn.Click += (_, _) =>
            {
                _activeFilter = "tag";
                _selectedTag = capturedTag;
                FilterListView.SelectedItem = null;
                RefreshNoteList();
            };
            SidebarTagsPanel.Children.Add(btn);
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
                Content = "×",
                FontSize = 10,
                Padding = new Thickness(3, 0, 3, 0),
                MinWidth = 0,
                MinHeight = 0,
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0)
            };
            ToolTipService.SetToolTip(removeBtn, $"Remove tag {tag}");
            removeBtn.Click += async (_, _) => await RemoveTagAsync(captured);

            var chip = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(8, 2, 4, 2),
                Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock { Text = $"#{tag}", FontSize = 11, VerticalAlignment = VerticalAlignment.Center },
                        removeBtn
                    }
                }
            };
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
        if (_notesService == null) return;
        var all = _notesService.GetAllNotes();
        RefreshSidebarTags(all);

        string query = NoteSearchBox?.Text?.Trim() ?? string.Empty;
        var list = _searchService.Search(
            all,
            query,
            filter: _activeFilter,
            selectedTag: _selectedTag,
            sortOrder: _sortOrder,
            bodyLoader: entry => _notesService.ReadNoteBody(entry));

        _displayedNotes.Clear();
        foreach (var entry in list)
        {
            _previewCache.TryGetValue(entry.Id, out var preview);
            _displayedNotes.Add(new NoteListItemVm(entry, preview));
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
            NotesListView.SelectedItem = match;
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
            RefreshEditorTagChips(entry);
            UpdateMarkdownPreview();
            UpdateOverflowMenuLabels(entry);
            SetSaveStatus("Saved", isError: false, showChip: true);
            _isDirty = false;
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

        try
        {
            var created = await Task.Run(() => _notesService.CreateNote(title: string.Empty, body: string.Empty));
            _previewCache[created.Id] = "Empty note";
            if (_activeFilter == "archived" || _activeFilter == "pinned")
            {
                _activeFilter = "all";
                FilterListView.SelectedIndex = 0;
            }
            RefreshNoteList(selectNoteId: created.Id);
            ShowEditorFor(created, string.Empty);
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

    private async void NotesListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NotesListView.SelectedItem is not NoteListItemVm vm || _notesService == null)
            return;

        if (_activeNote?.Id == vm.Id) return;

        await FlushPendingSaveAsync();

        try
        {
            var entry = vm.Entry;
            string body = await Task.Run(() => _notesService.ReadNoteBody(entry));
            _searchService.SetCachedBody(entry.Id, body);
            if (!entry.IsSensitive)
                _previewCache[entry.Id] = MakePreview(body);
            ShowEditorFor(entry, body);
        }
        catch
        {
            _activeNote = vm.Entry;
            EditorEmptyState.Visibility = Visibility.Collapsed;
            EditorPanel.Visibility = Visibility.Visible;
            _loadingEditor = true;
            NoteTitleBox.Text = vm.Entry.Title;
            NoteBodyBox.Text = string.Empty;
            _loadingEditor = false;
            SetSaveStatus("Unable to decrypt note", isError: true, showChip: true);
        }
    }

    private void NoteTitleBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loadingEditor || _activeNote == null) return;
        MarkDirtyAndScheduleSave();
    }

    private void NoteBodyBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loadingEditor || _activeNote == null) return;
        if (_editorMode != "edit") UpdateMarkdownPreview();
        MarkDirtyAndScheduleSave();
    }

    private void UpdateMarkdownPreview()
    {
        if (MarkdownPreviewHost == null) return;
        MarkdownPreviewHost.Content = MarkdownService.RenderToElement(NoteBodyBox.Text);
    }

    private void EditorMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not string mode) return;
        _editorMode = mode;
        ModeEditBtn.IsChecked = mode == "edit";
        ModeSplitBtn.IsChecked = mode == "split";
        ModePreviewBtn.IsChecked = mode == "preview";

        switch (mode)
        {
            case "preview":
                EditCol.Width = new GridLength(0);
                NoteBodyBox.Visibility = Visibility.Collapsed;
                PreviewCol.Width = new GridLength(1, GridUnitType.Star);
                PreviewPane.BorderThickness = new Thickness(0);
                PreviewPane.Visibility = Visibility.Visible;
                UpdateMarkdownPreview();
                break;
            case "split":
                EditCol.Width = new GridLength(1, GridUnitType.Star);
                NoteBodyBox.Visibility = Visibility.Visible;
                PreviewCol.Width = new GridLength(1, GridUnitType.Star);
                PreviewPane.BorderThickness = new Thickness(1, 0, 0, 0);
                PreviewPane.Visibility = Visibility.Visible;
                UpdateMarkdownPreview();
                break;
            default:
                EditCol.Width = new GridLength(1, GridUnitType.Star);
                NoteBodyBox.Visibility = Visibility.Visible;
                PreviewCol.Width = new GridLength(0);
                PreviewPane.Visibility = Visibility.Collapsed;
                break;
        }
    }

    private void WrapSelection(string prefix, string suffix, string placeholder)
    {
        int start = NoteBodyBox.SelectionStart;
        int len = NoteBodyBox.SelectionLength;
        string text = NoteBodyBox.Text ?? string.Empty;
        string selected = len > 0 ? text.Substring(start, len) : placeholder;
        string replacement = prefix + selected + suffix;
        NoteBodyBox.Text = text.Substring(0, start) + replacement + text.Substring(start + len);
        NoteBodyBox.Focus(FocusState.Programmatic);
        NoteBodyBox.SelectionStart = start + prefix.Length;
        NoteBodyBox.SelectionLength = selected.Length;
    }

    private void InsertLinePrefix(string prefix)
    {
        int start = NoteBodyBox.SelectionStart;
        string text = NoteBodyBox.Text ?? string.Empty;
        int lineStart = text.LastIndexOf('\n', Math.Max(0, start - 1)) + 1;
        NoteBodyBox.Text = text.Substring(0, lineStart) + prefix + text.Substring(lineStart);
        NoteBodyBox.Focus(FocusState.Programmatic);
        NoteBodyBox.SelectionStart = start + prefix.Length;
        NoteBodyBox.SelectionLength = 0;
    }

    private void FmtBold_Click(object sender, RoutedEventArgs e) => WrapSelection("**", "**", "bold text");
    private void FmtItalic_Click(object sender, RoutedEventArgs e) => WrapSelection("*", "*", "italic text");
    private void FmtCode_Click(object sender, RoutedEventArgs e) => WrapSelection("`", "`", "code");
    private void FmtLink_Click(object sender, RoutedEventArgs e) => WrapSelection("[", "](https://)", "link text");
    private void FmtChecklist_Click(object sender, RoutedEventArgs e) => InsertLinePrefix("- [ ] ");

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
            else if (e.Key == VirtualKey.K) { e.Handled = true; WrapSelection("[", "](https://)", "link text"); }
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
            var copy = await Task.Run(() => _notesService.CreateNote(copyTitle, NoteBodyBox.Text, _activeNote.Tags, _activeNote.IsSensitive));
            _searchService.SetCachedBody(copy.Id, NoteBodyBox.Text);
            if (!copy.IsSensitive) _previewCache[copy.Id] = MakePreview(NoteBodyBox.Text);
            RefreshNoteList(selectNoteId: copy.Id);
            ShowEditorFor(copy, NoteBodyBox.Text);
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

        var count = _activeNote.AttachmentObjectIds.Count;
        var panel = new StackPanel { Spacing = 10, MinWidth = 300 };
        panel.Children.Add(new TextBlock
        {
            Text = count == 0
                ? "No attachments linked to this note yet."
                : $"{count} encrypted vault file{(count == 1 ? "" : "s")} linked to this note.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Attachments reuse the vault's existing Files storage and encryption pipeline.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 11.5,
            Opacity = 0.7
        });

        var dlg = new ContentDialog
        {
            Title = "Note Attachments",
            Content = panel,
            PrimaryButtonText = "Add file…",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot
        };

        if (await dlg.ShowAsync() == ContentDialogResult.Primary)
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
