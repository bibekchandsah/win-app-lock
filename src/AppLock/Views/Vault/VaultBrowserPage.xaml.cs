using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Windows.ApplicationModel.DataTransfer;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using AppLock.Models.Vault;
using AppLock.Services;
using AppLock.Services.Vault;
using AppLock.ViewModels.Vault;
using WinRT.Interop;

namespace AppLock.Views.Vault;

public sealed partial class VaultBrowserPage : Page
{
    public VaultBrowserViewModel? ViewModel { get; private set; }

    private CancellationTokenSource? _opCts;
    private readonly Dictionary<Guid, ImageSource> _thumbnailCache = new();
    private CancellationTokenSource? _thumbCts;

    private ElementTheme CurrentActualTheme =>
        (XamlRoot?.Content as FrameworkElement)?.ActualTheme ?? ServiceContainer.CurrentTheme;

    public VaultBrowserPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        if (e.Parameter is VaultSession session)
        {
            ViewModel = new VaultBrowserViewModel(session);
        }
        else if (e.Parameter is Guid vaultId)
        {
            var s = ServiceContainer.VaultSessionManager.GetSession(vaultId);
            if (s != null)
                ViewModel = new VaultBrowserViewModel(s);
        }

        if (ViewModel == null)
        {
            Frame.Navigate(typeof(VaultPage));
            return;
        }

        ServiceContainer.VaultSessionManager.VaultLocked += OnVaultLocked;
        TempOpenService.OpenCountChanged += OnTempSessionsChanged;
        NotesTabControl.AttachSession(ViewModel.Session);
        UpdateOpenFilesBanner();
        _ = UpdateHelloButtonsAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        ServiceContainer.VaultSessionManager.VaultLocked -= OnVaultLocked;
        TempOpenService.OpenCountChanged -= OnTempSessionsChanged;
        _ = NotesTabControl.FlushPendingSaveAsync();
        NotesTabControl.ClearSession();
    }

    private void FilesTabButton_Click(object sender, RoutedEventArgs e)
    {
        FilesTabButton.IsChecked = true;
        NotesTabButton.IsChecked = false;
        _ = NotesTabControl.FlushPendingSaveAsync();
        NotesTabControl.Visibility = Visibility.Collapsed;
        FilesBreadcrumbRow.Visibility = Visibility.Visible;
        FilesCommandBar.Visibility = Visibility.Visible;
        FilesContentGrid.Visibility = Visibility.Visible;
        FilesProgressPanel.Visibility = GetProgressVisibility(ViewModel?.IsOperationRunning ?? false);
        ViewModel?.Refresh();
    }

    private void NotesTabButton_Click(object sender, RoutedEventArgs e)
    {
        FilesTabButton.IsChecked = false;
        NotesTabButton.IsChecked = true;
        FilesBreadcrumbRow.Visibility = Visibility.Collapsed;
        FilesCommandBar.Visibility = Visibility.Collapsed;
        FilesContentGrid.Visibility = Visibility.Collapsed;
        FilesProgressPanel.Visibility = Visibility.Collapsed;
        NotesTabControl.Visibility = Visibility.Visible;
        NotesTabControl.RefreshNotes();
    }

    private void NotesTabControl_VaultDataChanged(object? sender, EventArgs e)
    {
        ViewModel?.Refresh();
    }

    private void OnTempSessionsChanged(object? sender, int count)
    {
        DispatcherQueue.TryEnqueue(UpdateOpenFilesBanner);
    }

    private void UpdateOpenFilesBanner()
    {
        if (ViewModel == null) return;
        var count = TempOpenService.GetActiveSessionsForVault(ViewModel.Session.VaultId).Count;
        OpenFilesInfoBar.IsOpen = count > 0;
        OpenFilesInfoBar.Message = count == 1
            ? "1 file currently open outside the vault in another application."
            : $"{count} files currently open outside the vault in another application.";
    }

    private async void CloseTempFilesButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel == null) return;
        await TempOpenService.CloseAllSessionsForVaultAsync(ViewModel.Session.VaultId);
        UpdateOpenFilesBanner();
        ViewModel.Refresh();
    }

    private void OnVaultLocked(object? sender, Guid id)
    {
        if (ViewModel?.Session.VaultId == id)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                NotesTabControl.ClearSession();
                Frame.Navigate(typeof(VaultPage));
            });
            _ = TempOpenService.CloseAllSessionsForVaultAsync(id);
        }
    }

    // ---- Function Bindings --------------------------------------------

    public Visibility GetNormalVisibility(bool isTrash) =>
        isTrash ? Visibility.Collapsed : Visibility.Visible;

    public Visibility GetTrashVisibility(bool isTrash) =>
        isTrash ? Visibility.Visible : Visibility.Collapsed;

    public Visibility GetEmptyVisibility(int count) =>
        count == 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility GetListVisibility(int count) =>
        count > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility GetListModeVisibility(bool isGrid) =>
        isGrid ? Visibility.Collapsed : Visibility.Visible;

    public Visibility GetGridModeVisibility(bool isGrid) =>
        isGrid ? Visibility.Visible : Visibility.Collapsed;

    public string GetViewModeLabel(bool isGrid) =>
        isGrid ? "List view" : "Grid view";

    public string GetViewModeTooltip(bool isGrid) =>
        isGrid ? "Switch to list view" : "Switch to grid view";

    public string GetViewModeGlyph(bool isGrid) =>
        isGrid ? "\uE8FD" : "\uF0E2";

    public Visibility GetProgressVisibility(bool running) =>
        running ? Visibility.Visible : Visibility.Collapsed;

    private void ViewModeToggleButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel == null) return;
        ViewModel.IsGridView = !ViewModel.IsGridView;
        UpdateOpenWithAppButtonState();
        if (ViewModel.IsGridView)
        {
            _ = LoadThumbnailsAsync();
        }
    }

    // ---- Selection Helpers --------------------------------------------

    private List<VaultItemViewModel> GetSelectedItems()
    {
        if (ViewModel == null) return new List<VaultItemViewModel>();
        var checkedItems = ViewModel.Items.Where(i => i.IsSelected).ToList();
        if (checkedItems.Count > 0) return checkedItems;
        var activeView = ViewModel.IsGridView ? (ListViewBase)FileGridView : FileListView;
        return activeView.SelectedItems.Cast<VaultItemViewModel>().ToList();
    }

    private void SelectAllCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel == null) return;
        bool checkAll = SelectAllCheckBox.IsChecked == true;
        foreach (var item in ViewModel.Items)
        {
            item.IsSelected = checkAll;
        }
        UpdateOpenWithAppButtonState();
    }

    private void ItemCheckBox_Click(object sender, RoutedEventArgs e)
    {
        UpdateSelectAllState();
    }

    private void FileView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateOpenWithAppButtonState();
    }

    private void UpdateOpenWithAppButtonState()
    {
        if (OpenWithAppButton == null || ViewModel == null) return;
        var selected = GetSelectedItems();
        // Enable only when at least one file is selected and NO folders are selected.
        OpenWithAppButton.IsEnabled = selected.Count > 0 && selected.All(i => !i.IsDirectory);
    }

    private void UpdateSelectAllState()
    {
        if (ViewModel == null || SelectAllCheckBox == null) return;
        if (ViewModel.Items.Count == 0)
        {
            SelectAllCheckBox.IsChecked = false;
            UpdateOpenWithAppButtonState();
            return;
        }

        int checkedCount = ViewModel.Items.Count(i => i.IsSelected);
        if (checkedCount == 0)
            SelectAllCheckBox.IsChecked = false;
        else if (checkedCount == ViewModel.Items.Count)
            SelectAllCheckBox.IsChecked = true;
        else
            SelectAllCheckBox.IsChecked = null;

        UpdateOpenWithAppButtonState();
    }

    private async Task LoadThumbnailsAsync()
    {
        if (ViewModel == null || !ViewModel.IsGridView) return;

        _thumbCts?.Cancel();
        _thumbCts = new CancellationTokenSource();
        var ct = _thumbCts.Token;

        var itemsSnapshot = ViewModel.Items.ToList();
        foreach (var item in itemsSnapshot)
        {
            if (ct.IsCancellationRequested || !ViewModel.IsGridView) break;
            if (item.IsDirectory || item.HasThumbnail) continue;

            if (_thumbnailCache.TryGetValue(item.Id, out var cached))
            {
                item.Thumbnail = cached;
                item.HasThumbnail = true;
                continue;
            }

            var category = PreviewService.GetCategory(item.Name);
            if (category != PreviewCategory.Image && category != PreviewCategory.Pdf)
                continue;

            try
            {
                using var memStream = await PreviewService.LoadToMemoryStreamAsync(ViewModel.Session, item.Model, ct);
                if (ct.IsCancellationRequested) break;

                if (category == PreviewCategory.Image)
                {
                    var bmp = new BitmapImage
                    {
                        DecodePixelWidth = 220
                    };
                    await bmp.SetSourceAsync(memStream);
                    _thumbnailCache[item.Id] = bmp;
                    item.Thumbnail = bmp;
                    item.HasThumbnail = true;
                }
                else if (category == PreviewCategory.Pdf)
                {
                    var pdf = await PdfDocument.LoadFromStreamAsync(memStream);
                    if (pdf.PageCount > 0)
                    {
                        using var page = pdf.GetPage(0);
                        using var pageStream = new InMemoryRandomAccessStream();
                        await page.RenderToStreamAsync(pageStream, new PdfPageRenderOptions { DestinationWidth = 220 });
                        pageStream.Seek(0);
                        var bmp = new BitmapImage();
                        await bmp.SetSourceAsync(pageStream);
                        _thumbnailCache[item.Id] = bmp;
                        item.Thumbnail = bmp;
                        item.HasThumbnail = true;
                    }
                }
            }
            catch
            {
                // Keep default file glyph if thumbnail decoding fails.
            }
        }
    }

    // ---- Navigation Handlers ------------------------------------------

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel == null) return;

        if (ViewModel.IsTrashMode || ViewModel.CurrentFolderId.HasValue)
        {
            ViewModel.NavigateUp();
        }
        else
        {
            Frame.Navigate(typeof(VaultPage));
        }
    }

    private async void LockNowButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel == null) return;
        await NotesTabControl.FlushPendingSaveAsync();
        var openCount = TempOpenService.GetActiveSessionsForVault(ViewModel.Session.VaultId).Count;
        if (openCount > 0)
        {
            var confirm = new ContentDialog
            {
                Title = "Files currently open",
                Content = new TextBlock
                {
                    Text = $"You have {openCount} file(s) open in another application. Locking will save your edits back to the vault and securely wipe the temporary copies. Proceed?",
                    TextWrapping = TextWrapping.Wrap
                },
                PrimaryButtonText = "Lock & save",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = this.XamlRoot,
                RequestedTheme = CurrentActualTheme
            };
            if (await confirm.ShowAsync() != ContentDialogResult.Primary)
                return;
        }

        await TempOpenService.CloseAllSessionsForVaultAsync(ViewModel.Session.VaultId);
        ServiceContainer.VaultSessionManager.Lock(ViewModel.Session.VaultId);
        Frame.Navigate(typeof(VaultPage));
    }

    private async void OpenWithAppButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel == null) return;
        var selected = GetSelectedItems();
        if (selected.Count == 0 || selected.Any(i => i.IsDirectory))
            return;

        await OpenMultipleWithAppAsync(selected);
    }

    private async Task OpenMultipleWithAppAsync(List<VaultItemViewModel> items)
    {
        if (ViewModel == null || items.Count == 0) return;

        var reg = ServiceContainer.Settings.Vault.Vaults.Find(v => v.Id == ViewModel.Session.VaultId);
        bool securePreviewOnly = reg?.SecurePreviewOnly ?? ServiceContainer.Settings.Vault.SecurePreviewOnly;
        if (securePreviewOnly)
        {
            var denied = new ContentDialog
            {
                Title = "Secure Preview Only",
                Content = new TextBlock { Text = "'Open with another app' is disabled in your vault security settings." },
                CloseButtonText = "OK",
                XamlRoot = this.XamlRoot,
                RequestedTheme = CurrentActualTheme
            };
            await denied.ShowAsync();
            return;
        }

        string msg = items.Count == 1
            ? "This creates a temporary decrypted copy while the file is open. Any changes you make will be re-encrypted back into the vault when closed. Choose Secure preview where possible."
            : $"This creates temporary decrypted copies for {items.Count} selected files while they are open. Any changes you make will be re-encrypted back into the vault when closed.";

        var confirm = new ContentDialog
        {
            Title = items.Count == 1 ? "Open with default app?" : $"Open {items.Count} files with default apps?",
            Content = new TextBlock
            {
                Text = msg,
                TextWrapping = TextWrapping.Wrap
            },
            PrimaryButtonText = items.Count == 1 ? "Open copy" : "Open all",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = this.XamlRoot,
            RequestedTheme = CurrentActualTheme
        };

        if (await confirm.ShowAsync() == ContentDialogResult.Primary)
        {
            bool useGenericName = ServiceContainer.Settings.Vault.TempGenericNames;
            foreach (var item in items)
            {
                await TempOpenService.OpenWithDefaultAppAsync(
                    ViewModel.Session,
                    item.Model,
                    useGenericName: useGenericName);
            }
            UpdateOpenFilesBanner();
        }
    }

    private async Task OpenWithAppAsync(VaultItemViewModel item)
    {
        await OpenMultipleWithAppAsync(new List<VaultItemViewModel> { item });
    }

    private void BreadcrumbBar_ItemClicked(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args)
    {
        if (ViewModel == null) return;
        if (args.Item is BreadcrumbItem item)
        {
            ViewModel.NavigateToFolder(item.FolderId);
        }
    }

    private async void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (ViewModel == null) return;
        if (ViewModel.IsContentSearch)
        {
            await ViewModel.RefreshAsync();
        }
        else
        {
            ViewModel.Refresh();
        }
    }

    private async void SearchModeButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel == null) return;

        ViewModel.IsContentSearch = !ViewModel.IsContentSearch;
        SearchModeLabel.Text = ViewModel.IsContentSearch ? "Content" : "Names";
        VaultSearchBox.PlaceholderText = ViewModel.IsContentSearch
            ? "Search encrypted content…"
            : "Search files…";

        await ViewModel.RefreshAsync();
    }

    private void TrashToggle_Click(object sender, RoutedEventArgs e)
    {
        ViewModel?.ToggleTrashMode();
    }

    private void FileListView_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not VaultItemViewModel item || ViewModel == null) return;

        if (item.IsDirectory && !item.IsTrash)
        {
            ViewModel.NavigateToFolder(item.Id);
        }
        else if (!item.IsDirectory && !item.IsTrash)
        {
            OpenPreview(item);
        }
    }

    private void OpenPreview(VaultItemViewModel item)
    {
        if (ViewModel == null) return;
        var win = new SecurePreviewWindow(ViewModel.Session, item.Model);
        win.Activate();
    }

    // ---- Add Files & Folders ------------------------------------------

    private async void AddFilesButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel == null) return;

        try
        {
            var picker = new FileOpenPicker();
            picker.FileTypeFilter.Add("*");
            picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;

            var hwnd = WindowNative.GetWindowHandle(App.MainWindowInstance);
            InitializeWithWindow.Initialize(picker, hwnd);

            var files = await picker.PickMultipleFilesAsync();
            if (files != null && files.Count > 0)
            {
                await ProcessFilesAddAsync(files.Select(f => f.Path).ToList());
            }
        }
        catch (Exception ex)
        {
            LogService.LogAction("Vault", $"AddFiles picker error: {ex.Message}");
        }
    }

    private async void AddFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel == null) return;

        try
        {
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;

            var hwnd = WindowNative.GetWindowHandle(App.MainWindowInstance);
            InitializeWithWindow.Initialize(picker, hwnd);

            var folder = await picker.PickSingleFolderAsync();
            if (folder != null)
            {
                await ProcessFolderAddAsync(folder.Path);
            }
        }
        catch (Exception ex)
        {
            LogService.LogAction("Vault", $"AddFolder picker error: {ex.Message}");
        }
    }

    private async void NewFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel == null) return;

        var box = new TextBox { PlaceholderText = "Folder name", CornerRadius = new CornerRadius(4) };
        var dialog = new ContentDialog
        {
            Title = "New folder",
            Content = box,
            PrimaryButtonText = "Create",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = this.XamlRoot,
            RequestedTheme = CurrentActualTheme
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(box.Text))
        {
            VaultOperations.CreateFolder(ViewModel.Session, box.Text, ViewModel.CurrentFolderId);
            ViewModel.Refresh();
        }
    }

    private async Task ProcessFilesAddAsync(IReadOnlyList<string> filePaths)
    {
        if (ViewModel == null || filePaths.Count == 0) return;

        _opCts = new CancellationTokenSource();
        ViewModel.IsOperationRunning = true;
        ViewModel.OperationProgress = 0;
        ViewModel.OperationStatusText = "Preparing to encrypt…";

        var reg = ServiceContainer.Settings.Vault.Vaults.Find(v => v.Id == ViewModel.Session.VaultId);
        bool deleteOriginal = reg?.DeleteOriginalsAfterVerify ?? ServiceContainer.Settings.Vault.DeleteOriginalsAfterVerify;

        try
        {
            for (int i = 0; i < filePaths.Count; i++)
            {
                _opCts.Token.ThrowIfCancellationRequested();
                var path = filePaths[i];
                var name = Path.GetFileName(path);

                int overallPct = (int)((double)i / filePaths.Count * 100);
                var progress = new Progress<(int Percent, string Status)>(p =>
                {
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        ViewModel.OperationProgress = overallPct + (p.Percent / filePaths.Count);
                        ViewModel.OperationStatusText = p.Status;
                    });
                });

                var res = await VaultOperations.AddFileAsync(
                    ViewModel.Session,
                    path,
                    ViewModel.CurrentFolderId,
                    deleteOriginal,
                    progress,
                    _opCts.Token);

                if (!res.Success && res.ErrorMessage != null)
                {
                    ViewModel.OperationErrors.Add($"{res.FileName}: {res.ErrorMessage}");
                    ViewModel.HasOperationErrors = true;
                }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            ViewModel.IsOperationRunning = false;
            ViewModel.Refresh();
        }
    }

    private async Task ProcessFolderAddAsync(string folderPath)
    {
        if (ViewModel == null) return;

        _opCts = new CancellationTokenSource();
        ViewModel.IsOperationRunning = true;
        ViewModel.OperationProgress = 0;
        ViewModel.OperationStatusText = "Adding folder…";

        var reg = ServiceContainer.Settings.Vault.Vaults.Find(v => v.Id == ViewModel.Session.VaultId);
        bool deleteOriginal = reg?.DeleteOriginalsAfterVerify ?? ServiceContainer.Settings.Vault.DeleteOriginalsAfterVerify;

        try
        {
            var progress = new Progress<(int Percent, string Status)>(p =>
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    ViewModel.OperationProgress = p.Percent;
                    ViewModel.OperationStatusText = p.Status;
                });
            });

            await VaultOperations.AddDirectoryAsync(
                ViewModel.Session,
                folderPath,
                ViewModel.CurrentFolderId,
                deleteOriginal,
                progress,
                _opCts.Token);
        }
        catch (OperationCanceledException) { }
        finally
        {
            ViewModel.IsOperationRunning = false;
            ViewModel.Refresh();
        }
    }

    // ---- Drag and Drop ------------------------------------------------

    private void Page_DragOver(object sender, DragEventArgs e)
    {
        if (ViewModel?.IsTrashMode == true)
        {
            e.AcceptedOperation = DataPackageOperation.None;
            return;
        }

        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "Add to Vault";
            e.DragUIOverride.IsCaptionVisible = true;
        }
    }

    private async void Page_Drop(object sender, DragEventArgs e)
    {
        if (ViewModel?.IsTrashMode == true) return;

        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            var items = await e.DataView.GetStorageItemsAsync();
            var filesToAdd = new List<string>();

            foreach (var item in items)
            {
                if (item is StorageFile f)
                {
                    filesToAdd.Add(f.Path);
                }
                else if (item is StorageFolder d)
                {
                    await ProcessFolderAddAsync(d.Path);
                }
            }

            if (filesToAdd.Count > 0)
            {
                await ProcessFilesAddAsync(filesToAdd);
            }
        }
    }

    // ---- Export -------------------------------------------------------

    private async void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel == null) return;

        var selected = GetSelectedItems();
        if (selected.Count == 0)
        {
            var dialog = new ContentDialog
            {
                Title = "Nothing selected",
                Content = new TextBlock { Text = "Please select one or more items to export." },
                CloseButtonText = "OK",
                XamlRoot = this.XamlRoot,
                RequestedTheme = CurrentActualTheme
            };
            await dialog.ShowAsync();
            return;
        }

        try
        {
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            picker.SuggestedStartLocation = PickerLocationId.Downloads;

            var hwnd = WindowNative.GetWindowHandle(App.MainWindowInstance);
            InitializeWithWindow.Initialize(picker, hwnd);

            var folder = await picker.PickSingleFolderAsync();
            if (folder == null) return;

            _opCts = new CancellationTokenSource();
            ViewModel.IsOperationRunning = true;
            ViewModel.OperationProgress = 0;
            ViewModel.OperationStatusText = "Exporting items…";

            for (int i = 0; i < selected.Count; i++)
            {
                _opCts.Token.ThrowIfCancellationRequested();
                var item = selected[i];
                var progress = new Progress<(int Percent, string Status)>(p =>
                {
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        ViewModel.OperationProgress = p.Percent;
                        ViewModel.OperationStatusText = p.Status;
                    });
                });

                await VaultOperations.ExportItemAsync(
                    ViewModel.Session,
                    item.Model,
                    folder.Path,
                    moveOut: false,
                    progress: progress,
                    ct: _opCts.Token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            LogService.LogAction("Vault", $"Export failed: {ex.Message}");
            var errDialog = new ContentDialog
            {
                Title = "Export failed",
                Content = new TextBlock { Text = ex.Message },
                CloseButtonText = "Close",
                XamlRoot = this.XamlRoot,
                RequestedTheme = CurrentActualTheme
            };
            await errDialog.ShowAsync();
        }
        finally
        {
            if (ViewModel != null) ViewModel.IsOperationRunning = false;
        }
    }

    // ---- Delete & Trash -----------------------------------------------

    private async void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel == null) return;

        var selected = GetSelectedItems();
        if (selected.Count == 0) return;

        if (ViewModel.IsTrashMode)
        {
            // Permanent delete confirmation
            var confirm = new ContentDialog
            {
                Title = "Permanently delete items?",
                Content = new TextBlock
                {
                    Text = $"Are you sure you want to permanently delete {selected.Count} item(s)? This cannot be undone.",
                    TextWrapping = TextWrapping.Wrap
                },
                PrimaryButtonText = "Delete permanently",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = this.XamlRoot,
                RequestedTheme = CurrentActualTheme
            };

            if (await confirm.ShowAsync() == ContentDialogResult.Primary)
            {
                foreach (var item in selected)
                {
                    VaultOperations.DeletePermanently(ViewModel.Session, item.Id);
                }
                ViewModel.Refresh();
            }
        }
        else
        {
            // Move to trash
            foreach (var item in selected)
            {
                VaultOperations.MoveToTrash(ViewModel.Session, item.Id);
            }
            ViewModel.Refresh();
        }
    }

    private void RestoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel == null) return;
        var selected = GetSelectedItems();
        foreach (var item in selected)
        {
            VaultOperations.RestoreFromTrash(ViewModel.Session, item.Id);
        }
        ViewModel.Refresh();
        NotesTabControl.RefreshNotes();
    }

    private async void EmptyTrashButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel == null) return;

        var confirm = new ContentDialog
        {
            Title = "Empty trash?",
            Content = new TextBlock
            {
                Text = "All items in the trash will be permanently deleted. This cannot be undone.",
                TextWrapping = TextWrapping.Wrap
            },
            PrimaryButtonText = "Empty trash",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = this.XamlRoot,
            RequestedTheme = CurrentActualTheme
        };

        if (await confirm.ShowAsync() == ContentDialogResult.Primary)
        {
            VaultOperations.EmptyTrash(ViewModel.Session);
            ViewModel.Refresh();
        }
    }

    private void CancelOperationButton_Click(object sender, RoutedEventArgs e)
    {
        _opCts?.Cancel();
    }

    // ---- Context Menu -------------------------------------------------

    private void Item_ContextRequested(UIElement sender, Microsoft.UI.Xaml.Input.ContextRequestedEventArgs args)
    {
        if (sender is not FrameworkElement elem || elem.DataContext is not VaultItemViewModel item || ViewModel == null) return;

        var flyout = new MenuFlyout();

        if (!item.IsTrash)
        {
            if (!item.IsDirectory && PreviewService.CanPreview(item.Name))
            {
                var previewItem = new MenuFlyoutItem { Text = "Preview", Icon = new SymbolIcon(Symbol.View) };
                previewItem.Click += (s, a) => OpenPreview(item);
                flyout.Items.Add(previewItem);
            }

            if (!item.IsDirectory)
            {
                var openWithItem = new MenuFlyoutItem { Text = "Open with default app", Icon = new SymbolIcon(Symbol.OpenFile) };
                openWithItem.Click += async (s, a) => await OpenWithAppAsync(item);
                flyout.Items.Add(openWithItem);
                flyout.Items.Add(new MenuFlyoutSeparator());
            }

            var renameItem = new MenuFlyoutItem { Text = "Rename", Icon = new SymbolIcon(Symbol.Rename) };
            renameItem.Click += async (s, a) =>
            {
                var box = new TextBox { Text = item.Name, CornerRadius = new CornerRadius(4) };
                var d = new ContentDialog
                {
                    Title = "Rename",
                    Content = box,
                    PrimaryButtonText = "Rename",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Primary,
                    XamlRoot = this.XamlRoot,
                    RequestedTheme = CurrentActualTheme
                };
                if (await d.ShowAsync() == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(box.Text))
                {
                    VaultOperations.RenameItem(ViewModel.Session, item.Id, box.Text);
                    ViewModel.Refresh();
                }
            };
            flyout.Items.Add(renameItem);

            var deleteItem = new MenuFlyoutItem { Text = "Move to trash", Icon = new SymbolIcon(Symbol.Delete) };
            deleteItem.Click += (s, a) =>
            {
                VaultOperations.MoveToTrash(ViewModel.Session, item.Id);
                ViewModel.Refresh();
            };
            flyout.Items.Add(deleteItem);
        }
        else
        {
            var restoreItem = new MenuFlyoutItem { Text = "Restore", Icon = new SymbolIcon(Symbol.Refresh) };
            restoreItem.Click += (s, a) =>
            {
                VaultOperations.RestoreFromTrash(ViewModel.Session, item.Id);
                ViewModel.Refresh();
                NotesTabControl.RefreshNotes();
            };
            flyout.Items.Add(restoreItem);

            var deletePermItem = new MenuFlyoutItem { Text = "Delete permanently", Icon = new SymbolIcon(Symbol.Delete) };
            deletePermItem.Click += (s, a) =>
            {
                VaultOperations.DeletePermanently(ViewModel.Session, item.Id);
                ViewModel.Refresh();
            };
            flyout.Items.Add(deletePermItem);
        }

        if (args.TryGetPosition(elem, out var point))
        {
            flyout.ShowAt(elem, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions
            {
                Position = point
            });
        }
        else
        {
            flyout.ShowAt(elem);
        }
        args.Handled = true;
    }

    // ---- Windows Hello enrollment -------------------------------------

    private async Task UpdateHelloButtonsAsync()
    {
        if (ViewModel == null) return;
        try
        {
            bool available = await HelloKeyService.IsAvailableAsync();
            bool enrolled  = HelloKeyService.IsEnrolledForVault(ViewModel.Session.VaultId);

            EnableHelloButton.Visibility  = (available && !enrolled) ? Visibility.Visible : Visibility.Collapsed;
            DisableHelloButton.Visibility = (available && enrolled)  ? Visibility.Visible : Visibility.Collapsed;
        }
        catch
        {
            EnableHelloButton.Visibility  = Visibility.Collapsed;
            DisableHelloButton.Visibility = Visibility.Collapsed;
        }
    }

    private async void EnableHelloButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel == null) return;
        try
        {
            var config = VaultStorage.LoadConfig(ViewModel.Session.VaultPath);
            HelloKeyService.Enroll(ViewModel.Session, config);
            VaultStorage.SaveConfig(ViewModel.Session.VaultPath, config, ViewModel.Session.ConfigMacKey);

            await UpdateHelloButtonsAsync();

            var dialog = new ContentDialog
            {
                Title = "Windows Hello Enabled",
                Content = "You can now unlock this vault using Windows Hello (PIN or biometrics) on this PC.",
                CloseButtonText = "OK",
                XamlRoot = this.XamlRoot,
                RequestedTheme = CurrentActualTheme
            };
            await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            var dialog = new ContentDialog
            {
                Title = "Windows Hello Enrollment Failed",
                Content = ex.Message,
                CloseButtonText = "OK",
                XamlRoot = this.XamlRoot,
                RequestedTheme = CurrentActualTheme
            };
            await dialog.ShowAsync();
        }
    }

    private async void DisableHelloButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel == null) return;
        try
        {
            var config = VaultStorage.LoadConfig(ViewModel.Session.VaultPath);
            HelloKeyService.Revoke(ViewModel.Session.VaultId, config);
            VaultStorage.SaveConfig(ViewModel.Session.VaultPath, config, ViewModel.Session.ConfigMacKey);

            await UpdateHelloButtonsAsync();

            var dialog = new ContentDialog
            {
                Title = "Windows Hello Removed",
                Content = "Windows Hello unlock has been removed for this vault.",
                CloseButtonText = "OK",
                XamlRoot = this.XamlRoot,
                RequestedTheme = CurrentActualTheme
            };
            await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            var dialog = new ContentDialog
            {
                Title = "Failed to Remove Windows Hello",
                Content = ex.Message,
                CloseButtonText = "OK",
                XamlRoot = this.XamlRoot,
                RequestedTheme = CurrentActualTheme
            };
            await dialog.ShowAsync();
        }
    }

    // ---- Secondary commands -------------------------------------------

    private async void VaultSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel == null) return;
        var reg = ServiceContainer.Settings.Vault.Vaults.Find(v => v.Id == ViewModel.Session.VaultId);
        if (reg == null) return;

        var dlg = new PerVaultSettingsDialog(reg) { XamlRoot = this.XamlRoot };
        await dlg.ShowAsync();
        VaultTitleText.Text = reg.Name;
    }

    private async void ChangePasswordButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel == null) return;
        var dlg = new ChangeVaultPasswordDialog(ViewModel.Session) { XamlRoot = this.XamlRoot };
        await dlg.ShowAsync();
    }

    private async void VerifyVaultButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel == null) return;
        var dlg = new VerifyVaultDialog(ViewModel.Session) { XamlRoot = this.XamlRoot };
        await dlg.ShowAsync();
    }

    private async void BackupVaultButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel == null) return;
        try
        {
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;

            var hwnd = WindowNative.GetWindowHandle(App.MainWindowInstance);
            InitializeWithWindow.Initialize(picker, hwnd);

            var folder = await picker.PickSingleFolderAsync();
            if (folder == null) return;

            var backupDest = Path.Combine(folder.Path, $"{ViewModel.Session.VaultName}_Backup_{DateTime.Now:yyyyMMdd_HHmmss}");
            Directory.CreateDirectory(backupDest);

            await VaultManager.BackupVaultAsync(ViewModel.Session.VaultPath, backupDest);

            var successDlg = new ContentDialog
            {
                Title = "Backup Complete",
                Content = $"Encrypted backup saved to:\n{backupDest}",
                CloseButtonText = "OK",
                XamlRoot = this.XamlRoot,
                RequestedTheme = CurrentActualTheme
            };
            await successDlg.ShowAsync();
        }
        catch (Exception ex)
        {
            var errDlg = new ContentDialog
            {
                Title = "Backup Failed",
                Content = ex.Message,
                CloseButtonText = "OK",
                XamlRoot = this.XamlRoot,
                RequestedTheme = CurrentActualTheme
            };
            await errDlg.ShowAsync();
        }
    }
}
