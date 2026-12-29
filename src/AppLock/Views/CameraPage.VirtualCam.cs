using System;
using System.Collections.Generic;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AppLock.Camera.Virtual;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.ApplicationModel.DataTransfer;
using Windows.Devices.Enumeration;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI;
using WinRT.Interop;

namespace AppLock.Views;

public sealed partial class CameraPage
{
    private CancellationTokenSource? _transcodeCts;
    private bool _isLoadingVirtualCamUi;
    private bool _isLoadingCameraChooser;
    private long _lastCustomColorPushTick;
    private long _lastWatermarkDragPushTick;
    private long _lastVideoSeekPushTick;
    private bool _isSeekingVideo;
    private bool _isGeneratingVideoThumbs;
    private Border? _draggingBorder;
    private WatermarkLayer? _selectedWatermarkLayer;
    private bool _draggingWatermark;
    private Windows.Foundation.Point _watermarkDragStart;
    private double _watermarkStartX;
    private double _watermarkStartY;

    private VirtualCameraHostService VCam => VirtualCameraHostService.Instance;

    private void InitVirtualCamUi()
    {
        bool supported = VirtualCameraHostService.IsWindows11Supported;
        VirtualCamUnsupportedInfo.IsOpen = !supported;
        WatermarksUnsupportedInfo.IsOpen = !supported;
        VirtualCamContentPanel.Visibility = supported ? Visibility.Visible : Visibility.Collapsed;
        WatermarksContentPanel.Visibility = supported ? Visibility.Visible : Visibility.Collapsed;

        VCam.RuntimeStatusChanged -= VirtualCam_RuntimeStatusChanged;
        VCam.RuntimeStatusChanged += VirtualCam_RuntimeStatusChanged;

        PopulateSystemFonts();
        RefreshVirtualCamUi();
        if (VCam.IsVirtualCameraRunning)
            PushVirtualCamConfig();
    }

    private void CleanupVirtualCamUi()
    {
        VCam.RuntimeStatusChanged -= VirtualCam_RuntimeStatusChanged;
        _transcodeCts?.Cancel();
    }

    private void VirtualCam_RuntimeStatusChanged(object? sender, VirtualCameraRuntimeStatus e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
            VirtualCamStatusLine.Text = VCam.FormatStatusLine();
            if ((!_isSeekingVideo || (Environment.TickCount64 - _lastVideoSeekPushTick > 400)) &&
                VCam.State.SourceMode == VirtualCameraSourceMode.Video && VideoSeekSlider != null)
            {
                _isSeekingVideo = false;
                double max = VideoSeekSlider.Maximum;
                double pos = Math.Clamp(e.VideoPositionSeconds, 0, max);
                _isLoadingVirtualCamUi = true;
                try
                {
                    VideoSeekSlider.Value = pos;
                    VideoPositionText.Text = FormatDurationShort(pos);
                }
                finally
                {
                    _isLoadingVirtualCamUi = false;
                }
            }
            }
            catch (Exception)
            {
                // A late status update after the page closed must never close the app.
            }
        });
    }

    private void PopulateSystemFonts()
    {
        if (LayerFontCombo.Items.Count > 0) return;
        try
        {
            using var fonts = new InstalledFontCollection();
            foreach (var fam in fonts.Families.OrderBy(f => f.Name))
                LayerFontCombo.Items.Add(fam.Name);
        }
        catch
        {
            LayerFontCombo.Items.Add("Segoe UI");
            LayerFontCombo.Items.Add("Arial");
            LayerFontCombo.Items.Add("Consolas");
        }
    }

    private static void LogCameraUi(string message)
    {
        try
        {
            string dir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppLock", "Logs");
            Directory.CreateDirectory(dir);
            File.AppendAllText(System.IO.Path.Combine(dir, "camera-ui.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}");
        }
        catch { }
    }

    private void RefreshVirtualCamUi(bool refreshCameraList = true)
    {
        try
        {
            RefreshVirtualCamUiCore(refreshCameraList);
        }
        catch (Exception ex)
        {
            // A failing UI refresh must not close the app; the log tells us what broke.
            LogCameraUi("RefreshVirtualCamUi failed: " + ex);
            VirtualCamInstallStatusText.Text = $"Camera page refresh failed: {ex.Message}";
        }
    }

    private void RefreshVirtualCamUiCore(bool refreshCameraList)
    {
        if (refreshCameraList) RefreshCameraChooser();
        _isLoadingVirtualCamUi = true;
        try
        {
            bool installed = VCam.IsComSourceInstalled;
            bool running = VCam.IsVirtualCameraRunning;

            string camName = VCam.ActiveCamera.Name;
            VirtualCamInstallStatusText.Text = installed
                ? (running ? $"{camName} is installed and active" : $"{camName} is installed (ready)")
                : "AppLock Camera driver not installed yet";

            InstallVirtualCamButton.Visibility = installed ? Visibility.Collapsed : Visibility.Visible;
            StartVirtualCamButton.IsEnabled = installed;
            StartVirtualCamButton.Content = running ? "Stop Virtual Camera" : "Start Virtual Camera";

            if (VirtualCamSuffixToggle != null && VirtualCamSuffixToggle.IsOn != VCam.ShowVirtualCameraSuffix)
            {
                bool previous = _isLoadingVirtualCamUi;
                _isLoadingVirtualCamUi = true;
                try { VirtualCamSuffixToggle.IsOn = VCam.ShowVirtualCameraSuffix; }
                finally { _isLoadingVirtualCamUi = previous; }
            }
            UninstallVirtualCamButton.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;

            var st = VCam.State;
            SrcCameraBtn.IsChecked = st.SourceMode == VirtualCameraSourceMode.Camera;
            SrcPictureBtn.IsChecked = st.SourceMode == VirtualCameraSourceMode.Picture;
            SrcVideoBtn.IsChecked = st.SourceMode == VirtualCameraSourceMode.Video;
            SrcColorBtn.IsChecked = st.SourceMode == VirtualCameraSourceMode.Color;

            MediaLibraryGrid.ItemsSource = null;
            MediaLibraryGrid.ItemsSource = st.MediaItems.Where(m => !m.IsWatermarkAsset).ToList();

            double usedMb = VCam.Store.GetUsedBytes() / (1024.0 * 1024.0);
            double capGb = st.LibraryCapBytes / (1024.0 * 1024.0 * 1024.0);
            MediaLibraryUsageText.Text = $"{usedMb:0.1} MB / {capGb:0.1} GB used";

            SelectComboByTag(FitModeCombo, st.FitMode.ToString());
            SelectComboByTag(OutputResolutionCombo, $"{st.OutputWidth}x{st.OutputHeight}");
            SelectComboByTag(OutputFpsCombo, st.OutputFps.ToString());
            SelectComboByTag(VideoEndCombo, st.VideoEndBehavior.ToString());
            SelectColorComboOrCustom(st.ColorHex);

            VideoLoopToggle.IsOn = st.VideoLoop;
            VideoStartBeginningToggle.IsOn = st.StartFromBeginning;
            VideoPauseResumeBtn.Content = st.VideoPaused ? "Resume" : "Pause";
            PlaybackSpeedSlider.Value = st.PlaybackSpeed;
            CrossfadeSlider.Value = st.CrossfadeEnabled ? st.TransitionMs : 0;
            FallbackMissingToggle.IsOn = st.FallbackToCameraOnMissing;
            WatermarkFlipHToggle.IsChecked = st.FlipHorizontal;
            WatermarkFlipVToggle.IsChecked = st.FlipVertical;

            VirtualCamStatusLine.Text = VCam.FormatStatusLine();
            UpdateVideoSeekPanel();

            RefreshWatermarkListAndCanvas();
            _ = EnsureMissingVideoThumbnailsAsync();
        }
        finally
        {
            _isLoadingVirtualCamUi = false;
        }
    }

    private string _cameraChooserSignature = string.Empty;

    private void RefreshCameraChooser()
    {
        _isLoadingCameraChooser = true;
        try
        {
            var cameras = VCam.Cameras;
            string signature = string.Join("|", cameras.Select(c =>
                c.Id + "=" + c.Name + (VCam.IsCameraRunning(c.Id) ? "+" : "-")));

            // Rebuilding the items resets the selection and fights with an open drop-down.
            // Only do it when the camera list really changed.
            if (!string.Equals(signature, _cameraChooserSignature, StringComparison.Ordinal))
            {
                _cameraChooserSignature = signature;
                VirtualCamCameraCombo.Items.Clear();
                foreach (var cam in cameras)
                {
                    string label = VCam.IsCameraRunning(cam.Id) ? cam.Name + " (running)" : cam.Name;
                    VirtualCamCameraCombo.Items.Add(new ComboBoxItem { Content = label, Tag = cam.Id });
                }
            }

            foreach (var item in VirtualCamCameraCombo.Items.OfType<ComboBoxItem>())
            {
                if (string.Equals(item.Tag?.ToString(), VCam.ActiveCameraId, StringComparison.OrdinalIgnoreCase))
                {
                    if (!ReferenceEquals(VirtualCamCameraCombo.SelectedItem, item))
                        VirtualCamCameraCombo.SelectedItem = item;
                    break;
                }
            }

            DeleteVirtualCamCameraButton.IsEnabled = !VCam.ActiveCamera.IsDefault;
            NewVirtualCamCameraButton.IsEnabled = cameras.Count < VirtualCameraHostService.MaxCameras;
        }
        catch (Exception ex)
        {
            VirtualCamInstallStatusText.Text = $"Camera list error: {ex.Message}";
        }
        finally
        {
            _isLoadingCameraChooser = false;
        }
    }

    private void VirtualCamCameraCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingCameraChooser) return;
        if (VirtualCamCameraCombo.SelectedItem is not ComboBoxItem item) return;

        string id = item.Tag?.ToString() ?? string.Empty;
        if (string.Equals(id, VCam.ActiveCameraId, StringComparison.OrdinalIgnoreCase)) return;

        // Never touch the ComboBox items from inside its own selection event. WinUI then
        // throws E_UNEXPECTED (0x8000FFFF "Catastrophic failure") and the app closes.
        LogCameraUi($"switch requested -> {id}");

        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                if (!VCam.SetActiveCamera(id)) return;
                LogCameraUi("active camera set");
                RefreshVirtualCamUi(refreshCameraList: false);
                LogCameraUi("ui refreshed");
                PushVirtualCamConfig();
                LogCameraUi("config pushed");
            }
            catch (Exception ex)
            {
                LogCameraUi("switch failed: " + ex);
                VirtualCamInstallStatusText.Text = $"Could not switch camera: {ex.Message}";
            }
        });
    }

    private async void NewVirtualCamCamera_Click(object sender, RoutedEventArgs e)
    {
        if (VCam.Cameras.Count >= VirtualCameraHostService.MaxCameras)
        {
            VirtualCamInstallStatusText.Text = $"You can create up to {VirtualCameraHostService.MaxCameras} virtual cameras.";
            return;
        }

        string? name = await PromptForCameraNameAsync(
            "New virtual camera",
            "Camera name (this is the name other apps see)",
            $"AppLock Camera {VCam.Cameras.Count + 1}");
        if (string.IsNullOrWhiteSpace(name)) return;

        VirtualCamInstallStatusText.Text = "Creating the camera...";
        var (ok, msg) = await VCam.AddCameraAsync(name);
        RefreshVirtualCamUi();
        if (ok) PushVirtualCamConfig();
        VirtualCamInstallStatusText.Text = msg;
    }

    private async void RenameVirtualCamCamera_Click(object sender, RoutedEventArgs e)
    {
        var cam = VCam.ActiveCamera;
        string? name = await PromptForCameraNameAsync("Rename virtual camera", "Camera name", cam.Name);
        if (string.IsNullOrWhiteSpace(name) ||
            string.Equals(name, cam.Name, StringComparison.Ordinal)) return;

        var (ok, msg) = await VCam.RenameCameraAsync(cam.Id, name);
        RefreshVirtualCamUi();
        if (ok) PushVirtualCamConfig();
        VirtualCamInstallStatusText.Text = msg;
    }

    private async void DeleteVirtualCamCamera_Click(object sender, RoutedEventArgs e)
    {
        var cam = VCam.ActiveCamera;
        if (cam.IsDefault)
        {
            VirtualCamInstallStatusText.Text = "The built-in AppLock Camera cannot be deleted.";
            return;
        }

        var confirm = new ContentDialog
        {
            Title = "Delete virtual camera",
            Content = $"Delete \"{cam.Name}\"? Apps that use it will stop receiving video.",
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot
        };

        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;

        var (ok, msg) = await VCam.DeleteCameraAsync(cam.Id);
        RefreshVirtualCamUi();
        if (ok) PushVirtualCamConfig();
        VirtualCamInstallStatusText.Text = msg;
    }

    private async Task<string?> PromptForCameraNameAsync(string title, string label, string initial)
    {
        var box = new TextBox
        {
            Text = initial,
            MaxLength = 40,
            SelectionStart = initial.Length
        };

        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(box);

        var dialog = new ContentDialog
        {
            Title = title,
            Content = panel,
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;
        string name = box.Text.Trim();
        return name.Length == 0 ? null : name;
    }

    private static void SelectComboByTag(ComboBox cb, string tag)
    {
        foreach (var item in cb.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                cb.SelectedItem = item;
                return;
            }
        }
        if (cb.Items.Count > 0 && cb.SelectedIndex < 0)
            cb.SelectedIndex = 0;
    }

    private void PushVirtualCamConfig()
    {
        if (_isLoadingVirtualCamUi) return;
        var physCam = (ViewModel.SelectedCamera != null && !VCam.IsOwnCameraName(ViewModel.SelectedCamera.Name))
            ? ViewModel.SelectedCamera
            : ViewModel.Cameras.FirstOrDefault(c => !VCam.IsOwnCameraName(c.Name));

        bool effectiveFlipH = VCam.State.SourceMode == VirtualCameraSourceMode.Camera
            ? (ViewModel.PreviewMirror ^ VCam.State.FlipHorizontal)
            : VCam.State.FlipHorizontal;
        VCam.State.MirrorWatermarksWithVideo = false;
        try
        {
            VCam.SaveAndPushConfig(
                physicalCameraDeviceId: physCam?.Id ?? string.Empty,
                flipH: effectiveFlipH,
                flipV: VCam.State.FlipVertical);
        }
        catch (Exception ex)
        {
            // A locked or read-only store file must not close the app.
            LogCameraUi("config save failed: " + ex);
            VirtualCamInstallStatusText.Text = $"Settings not saved: {ex.Message}";
        }
        VirtualCamStatusLine.Text = VCam.FormatStatusLine();
    }

    private async void VirtualCamSuffixToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isLoadingVirtualCamUi) return;
        bool show = VirtualCamSuffixToggle.IsOn;
        VirtualCamSuffixToggle.IsEnabled = false;
        try
        {
            var (ok, msg) = await VCam.SetVirtualCameraSuffixAsync(show);
            VirtualCamInstallStatusText.Text = msg;
            if (!ok)
            {
                bool previous = _isLoadingVirtualCamUi;
                _isLoadingVirtualCamUi = true;
                try { VirtualCamSuffixToggle.IsOn = !show; }
                finally { _isLoadingVirtualCamUi = previous; }
            }
            RefreshVirtualCamUi();
        }
        catch (Exception ex)
        {
            LogCameraUi("display name change failed: " + ex);
            VirtualCamInstallStatusText.Text = $"Name not changed: {ex.Message}";
        }
        finally
        {
            VirtualCamSuffixToggle.IsEnabled = true;
        }
    }

    private async void InstallVirtualCam_Click(object sender, RoutedEventArgs e)
    {
        InstallVirtualCamButton.IsEnabled = false;
        VirtualCamInstallStatusText.Text = "Installing AppLock Camera...";
        try
        {
            await StopPreviewInternalAsync();
            await VCam.StopVirtualCameraAsync();
            var (ok, msg) = await VCam.InstallComSourceAsync();
            if (ok)
            {
                PushVirtualCamConfig();
                var (started, startMsg) = await VCam.StartVirtualCameraAsync();
                if (!started) msg = startMsg;
                await ViewModel.LoadAsync();
            }
            RefreshVirtualCamUi();
            if (!ok || !string.IsNullOrEmpty(msg))
                VirtualCamInstallStatusText.Text = msg;
        }
        finally
        {
            InstallVirtualCamButton.IsEnabled = true;
        }
    }

    private async void ToggleVirtualCamHost_Click(object sender, RoutedEventArgs e)
    {
        StartVirtualCamButton.IsEnabled = false;
        try
        {
            if (VCam.IsVirtualCameraRunning)
            {
                // Close the "what others see" preview first: stopping the camera while the
                // preview still holds the device invalidates it for the next start.
                if (PreviewVirtualCamToggle?.IsChecked == true)
                {
                    await StopPreviewInternalAsync();
                    PreviewVirtualCamToggle.IsChecked = false;
                }
                await VCam.StopVirtualCameraAsync();
                RefreshVirtualCamUi();
                await ViewModel.LoadAsync();
            }
            else
            {
                PushVirtualCamConfig();
                var (ok, msg) = await VCam.StartVirtualCameraAsync();
                if (ok) await ViewModel.LoadAsync();
                RefreshVirtualCamUi();
                if (!ok) VirtualCamInstallStatusText.Text = msg;
            }
        }
        finally
        {
            StartVirtualCamButton.IsEnabled = true;
        }
    }

    private async void UninstallVirtualCam_Click(object sender, RoutedEventArgs e)
    {
        await StopPreviewInternalAsync();
        await VCam.StopVirtualCameraAsync();
        var (_, msg) = await VCam.UninstallComSourceAsync(purgeMedia: false);
        RefreshVirtualCamUi();
        VirtualCamInstallStatusText.Text = msg;
    }

    private void VirtualCamSource_Click(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton btn && Enum.TryParse<VirtualCameraSourceMode>(btn.Tag?.ToString(), out var mode))
        {
            VCam.State.SourceMode = mode;
            if (mode == VirtualCameraSourceMode.Picture &&
                (VCam.State.FindMedia(VCam.State.ActiveMediaId)?.IsVideo ?? true))
            {
                var pic = VCam.State.MediaItems.FirstOrDefault(m => !m.IsVideo && !m.IsWatermarkAsset);
                if (pic != null) VCam.State.ActiveMediaId = pic.Id;
            }
            else if (mode == VirtualCameraSourceMode.Video &&
                !(VCam.State.FindMedia(VCam.State.ActiveMediaId)?.IsVideo ?? false))
            {
                var vid = VCam.State.MediaItems.FirstOrDefault(m => m.IsVideo);
                if (vid != null) VCam.State.ActiveMediaId = vid.Id;
            }
            PushVirtualCamConfig();
            RefreshVirtualCamUi();
        }
    }

    private void PanicPicture_Click(object sender, RoutedEventArgs e)
    {
        VCam.PanicSwitchToPicture();
        RefreshVirtualCamUi();
    }

    // ── Media Import & Library ───────────────────────────────────────────────

    private async void BrowseMedia_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        foreach (var ext in VirtualCameraStore.SupportedImageExtensions.Concat(VirtualCameraStore.SupportedVideoExtensions))
            picker.FileTypeFilter.Add(ext);

        if (App.MainWindowInstance != null)
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindowInstance));

        var files = await picker.PickMultipleFilesAsync();
        if (files == null || files.Count == 0) return;

        foreach (var file in files)
            await ImportMediaPathAsync(file.Path);
    }

    private void VirtualCamMedia_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
            e.AcceptedOperation = DataPackageOperation.Copy;
    }

    private async void VirtualCamMedia_Drop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var items = await e.DataView.GetStorageItemsAsync();
        foreach (var item in items.OfType<StorageFile>())
            await ImportMediaPathAsync(item.Path);
    }

    private async Task ImportMediaPathAsync(string path, bool isWatermarkLogo = false)
    {
        string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        try
        {
            if (VirtualCameraStore.SupportedImageExtensions.Contains(ext))
            {
                var media = await VCam.Store.ImportPictureAsync(path, VCam.State.BackgroundColorHex, VCam.State.LibraryCapBytes, isWatermarkLogo);
                VCam.State.MediaItems.Add(media);
                if (!isWatermarkLogo)
                {
                    VCam.State.ActiveMediaId = media.Id;
                    if (string.IsNullOrEmpty(VCam.State.FallbackPictureId))
                        VCam.State.FallbackPictureId = media.Id;
                    VCam.State.SourceMode = VirtualCameraSourceMode.Picture;
                }
                PushVirtualCamConfig();
                RefreshVirtualCamUi();
            }
            else if (VirtualCameraStore.SupportedVideoExtensions.Contains(ext) && !isWatermarkLogo)
            {
                _transcodeCts?.Cancel();
                _transcodeCts = new CancellationTokenSource();
                TranscodeProgressPanel.Visibility = Visibility.Visible;
                TranscodeProgressBar.Value = 0;
                TranscodeStatusText.Text = $"Transcoding {System.IO.Path.GetFileName(path)}...";

                var prog = new Progress<double>(pct => DispatcherQueue.TryEnqueue(() => TranscodeProgressBar.Value = pct));
                var media = await VCam.Store.ImportVideoAsync(path, VCam.State.OutputFps, VCam.State.LibraryCapBytes, prog, _transcodeCts.Token);
                VCam.State.MediaItems.Add(media);
                VCam.State.ActiveMediaId = media.Id;
                VCam.State.SourceMode = VirtualCameraSourceMode.Video;
                PushVirtualCamConfig();
                RefreshVirtualCamUi();
            }
            else
            {
                ViewModel.PreviewStatus = $"Unsupported file type: {ext}";
            }
        }
        catch (OperationCanceledException)
        {
            ViewModel.PreviewStatus = "Video import cancelled.";
        }
        catch (Exception ex)
        {
            ViewModel.PreviewStatus = $"Import failed: {ex.Message}";
        }
        finally
        {
            TranscodeProgressPanel.Visibility = Visibility.Collapsed;
        }
    }

    private void CancelTranscode_Click(object sender, RoutedEventArgs e)
    {
        _transcodeCts?.Cancel();
    }

    // Keeps the media cards in full rows: the cards grow to fill the card width,
    // so no empty strip is left on the right side of the library.
    private void MediaLibraryGrid_Loaded(object sender, RoutedEventArgs e)
    {
        DispatcherQueue.TryEnqueue(() => UpdateMediaLibraryItemWidth());
    }

    private void MediaLibraryGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        DispatcherQueue.TryEnqueue(() => UpdateMediaLibraryItemWidth());
    }

    private void UpdateMediaLibraryItemWidth(int attempt = 0)
    {
        if (MediaLibraryGrid == null) return;
        if (MediaLibraryGrid.ItemsPanelRoot is not ItemsWrapGrid panel)
        {
            // The panel may be created a moment after the first layout pass.
            if (attempt < 10)
                DispatcherQueue.TryEnqueue(() => UpdateMediaLibraryItemWidth(attempt + 1));
            return;
        }

        double width = MediaLibraryGrid.ActualWidth - 6;
        if (width <= 0) return;

        int columns = width >= 760 ? 4 : width >= 560 ? 3 : width >= 360 ? 2 : 1;
        double itemWidth = Math.Floor(width / columns);
        if (itemWidth < 120) itemWidth = 120;
        if (Math.Abs(panel.ItemWidth - itemWidth) > 0.5)
            panel.ItemWidth = itemWidth;
    }

    private void MediaLibraryGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingVirtualCamUi) return;
        if (MediaLibraryGrid.SelectedItem is VirtualCameraMediaItem item)
        {
            VCam.State.ActiveMediaId = item.Id;
            VCam.State.SourceMode = item.IsVideo ? VirtualCameraSourceMode.Video : VirtualCameraSourceMode.Picture;
            PushVirtualCamConfig();
            RefreshVirtualCamUi();
        }
    }

    private async void RenameMedia_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem item && item.Tag is string id)
        {
            var media = VCam.State.FindMedia(id);
            if (media == null) return;
            var box = new TextBox { Text = media.Name };
            var dlg = new ContentDialog
            {
                Title = "Rename media",
                Content = box,
                PrimaryButtonText = "Save",
                CloseButtonText = "Cancel",
                XamlRoot = XamlRoot
            };
            if (await dlg.ShowAsync() == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(box.Text))
            {
                media.Name = box.Text.Trim();
                PushVirtualCamConfig();
                RefreshVirtualCamUi();
            }
        }
    }

    private async void ReplaceMedia_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem item && item.Tag is string id)
        {
            var old = VCam.State.FindMedia(id);
            if (old == null) return;
            var picker = new FileOpenPicker();
            foreach (var ext in old.IsVideo ? VirtualCameraStore.SupportedVideoExtensions : VirtualCameraStore.SupportedImageExtensions)
                picker.FileTypeFilter.Add(ext);
            if (App.MainWindowInstance != null)
                InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindowInstance));
            var file = await picker.PickSingleFileAsync();
            if (file == null) return;

            VCam.Store.DeleteMediaFile(old);
            VCam.State.MediaItems.Remove(old);
            await ImportMediaPathAsync(file.Path);
        }
    }

    private void SetFallbackPicture_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem item && item.Tag is string id)
        {
            VCam.State.FallbackPictureId = id;
            PushVirtualCamConfig();
        }
    }

    private void DeleteMedia_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem item && item.Tag is string id)
        {
            var media = VCam.State.FindMedia(id);
            if (media == null) return;
            VCam.Store.DeleteMediaFile(media);
            VCam.State.MediaItems.Remove(media);
            if (VCam.State.ActiveMediaId == id) VCam.State.ActiveMediaId = string.Empty;
            if (VCam.State.FallbackPictureId == id) VCam.State.FallbackPictureId = string.Empty;
            PushVirtualCamConfig();
            RefreshVirtualCamUi();
        }
    }

    private void DeleteAllMedia_Click(object sender, RoutedEventArgs e)
    {
        VCam.Store.DeleteAllMediaCopies(VCam.State);
        PushVirtualCamConfig();
        RefreshVirtualCamUi();
    }

    // ── Options & Video Playback ─────────────────────────────────────────────

    private void VirtualCamOption_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingVirtualCamUi || !IsLoaded) return;

        if (FitModeCombo.SelectedItem is ComboBoxItem fit && Enum.TryParse<MediaFitMode>(fit.Tag?.ToString(), out var fm))
            VCam.State.FitMode = fm;

        if (OutputResolutionCombo.SelectedItem is ComboBoxItem res && res.Tag?.ToString() is string rs)
        {
            var parts = rs.Split('x');
            if (parts.Length == 2 && int.TryParse(parts[0], out int w) && int.TryParse(parts[1], out int h))
            {
                VCam.State.OutputWidth = w;
                VCam.State.OutputHeight = h;
            }
        }

        if (OutputFpsCombo.SelectedItem is ComboBoxItem fpsItem && int.TryParse(fpsItem.Tag?.ToString(), out int fps))
            VCam.State.OutputFps = fps;

        if (VideoEndCombo.SelectedItem is ComboBoxItem endItem && Enum.TryParse<VideoEndBehavior>(endItem.Tag?.ToString(), out var eb))
            VCam.State.VideoEndBehavior = eb;

        if (ColorPresetCombo.SelectedItem is ComboBoxItem colItem && colItem.Tag is string hex)
        {
            if (string.Equals(hex, "CUSTOM", StringComparison.OrdinalIgnoreCase))
            {
                if (ReferenceEquals(sender, ColorPresetCombo))
                {
                    CustomColorFlyout.ShowAt(CustomColorSwatchBtn);
                    return;
                }
            }
            else
            {
                VCam.State.ColorHex = hex;
                VCam.State.BackgroundColorHex = hex;
                CustomColorComboItem.Content = "Custom color...";
                if (TryParseHexColor(hex, out var presetColor))
                    CustomColorSwatch.Background = new SolidColorBrush(presetColor);
            }
        }

        PushVirtualCamConfig();
    }

    private void SelectColorComboOrCustom(string? hex)
    {
        var color = TryParseHexColor(hex, out var parsed) ? parsed : Color.FromArgb(255, 0x1A, 0x1B, 0x26);
        CustomColorSwatch.Background = new SolidColorBrush(color);

        foreach (var item in ColorPresetCombo.Items.OfType<ComboBoxItem>())
        {
            var tag = item.Tag?.ToString();
            if (!string.Equals(tag, "CUSTOM", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(tag, hex, StringComparison.OrdinalIgnoreCase))
            {
                CustomColorComboItem.Content = "Custom color...";
                ColorPresetCombo.SelectedItem = item;
                return;
            }
        }

        CustomColorComboItem.Content = $"Custom (#{color.R:X2}{color.G:X2}{color.B:X2})";
        ColorPresetCombo.SelectedItem = CustomColorComboItem;
    }

    private void CustomColorFlyout_Opening(object? sender, object e)
    {
        if (TryParseHexColor(VCam.State.ColorHex, out var current))
        {
            _isLoadingVirtualCamUi = true;
            try
            {
                VirtualCamColorPicker.Color = current;
            }
            finally
            {
                _isLoadingVirtualCamUi = false;
            }
        }
    }

    private void VirtualCamColorPicker_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        if (_isLoadingVirtualCamUi || !IsLoaded) return;

        var c = args.NewColor;
        string hex = $"#FF{c.R:X2}{c.G:X2}{c.B:X2}";
        VCam.State.ColorHex = hex;
        VCam.State.BackgroundColorHex = hex;

        _isLoadingVirtualCamUi = true;
        try
        {
            CustomColorSwatch.Background = new SolidColorBrush(c);
            CustomColorComboItem.Content = $"Custom (#{c.R:X2}{c.G:X2}{c.B:X2})";
            ColorPresetCombo.SelectedItem = CustomColorComboItem;
        }
        finally
        {
            _isLoadingVirtualCamUi = false;
        }

        long now = Environment.TickCount64;
        if (now - _lastCustomColorPushTick >= 120)
        {
            _lastCustomColorPushTick = now;
            PushVirtualCamConfig();
        }
    }

    private void CustomColorFlyout_Closed(object? sender, object e)
    {
        if (!IsLoaded) return;
        PushVirtualCamConfig();
    }

    private static bool TryParseHexColor(string? hex, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        var s = hex.Trim().TrimStart('#');
        if (s.Length == 6) s = "FF" + s;
        if (s.Length != 8) return false;
        if (!byte.TryParse(s.Substring(0, 2), System.Globalization.NumberStyles.HexNumber, null, out byte a) ||
            !byte.TryParse(s.Substring(2, 2), System.Globalization.NumberStyles.HexNumber, null, out byte r) ||
            !byte.TryParse(s.Substring(4, 2), System.Globalization.NumberStyles.HexNumber, null, out byte g) ||
            !byte.TryParse(s.Substring(6, 2), System.Globalization.NumberStyles.HexNumber, null, out byte b))
        {
            return false;
        }
        color = Color.FromArgb(a, r, g, b);
        return true;
    }

    private void VirtualCamToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoadingVirtualCamUi || !IsLoaded) return;
        VCam.State.VideoLoop = VideoLoopToggle.IsOn;
        VCam.State.StartFromBeginning = VideoStartBeginningToggle.IsOn;
        VCam.State.FallbackToCameraOnMissing = FallbackMissingToggle.IsOn;
        PushVirtualCamConfig();
    }

    private void VirtualCamSlider_Changed(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_isLoadingVirtualCamUi || !IsLoaded) return;
        VCam.State.PlaybackSpeed = PlaybackSpeedSlider.Value;
        VCam.State.TransitionMs = (int)CrossfadeSlider.Value;
        VCam.State.CrossfadeEnabled = VCam.State.TransitionMs > 0;
        PushVirtualCamConfig();
    }

    private void UpdateVideoSeekPanel()
    {
        if (VideoSeekPanel == null) return;
        var st = VCam.State;
        var activeVid = st.FindMedia(st.ActiveMediaId);
        bool show = st.SourceMode == VirtualCameraSourceMode.Video && activeVid != null && activeVid.IsVideo && activeVid.DurationSeconds > 0.1;
        VideoSeekPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show || activeVid == null) return;

        VideoSeekSlider.Maximum = Math.Max(1.0, activeVid.DurationSeconds);
        VideoSeekSlider.Value = Math.Clamp(st.VideoSeekSeconds, 0, VideoSeekSlider.Maximum);
        VideoPositionText.Text = FormatDurationShort(VideoSeekSlider.Value);
        VideoDurationText.Text = FormatDurationShort(activeVid.DurationSeconds);
    }

    private static string FormatDurationShort(double seconds)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return ts.TotalHours >= 1 ? ts.ToString(@"h\:mm\:ss") : ts.ToString(@"m\:ss");
    }

    private async Task EnsureMissingVideoThumbnailsAsync()
    {
        if (_isGeneratingVideoThumbs) return;
        var videos = VCam.State.MediaItems
            .Where(m => m.IsVideo && !m.IsWatermarkAsset && !File.Exists(m.VideoThumbFilePath))
            .ToList();
        if (videos.Count == 0) return;

        _isGeneratingVideoThumbs = true;
        try
        {
            bool anyCreated = false;
            foreach (var v in videos)
            {
                if (await VCam.Store.EnsureVideoThumbnailAsync(v))
                    anyCreated = true;
            }
            if (anyCreated)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    MediaLibraryGrid.ItemsSource = null;
                    MediaLibraryGrid.ItemsSource = VCam.State.MediaItems.Where(m => !m.IsWatermarkAsset).ToList();
                });
            }
        }
        finally
        {
            _isGeneratingVideoThumbs = false;
        }
    }

    private void VideoSeekSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_isLoadingVirtualCamUi || !IsLoaded) return;
        _isSeekingVideo = true;
        double sec = Math.Round(e.NewValue, 2);
        VideoPositionText.Text = FormatDurationShort(sec);
        VCam.State.VideoSeekSeconds = sec;

        long now = Environment.TickCount64;
        if (now - _lastVideoSeekPushTick >= 120)
        {
            _lastVideoSeekPushTick = now;
            VCam.State.VideoSeekNonce++;
            PushVirtualCamConfig();
        }
    }

    private void VideoSeekSlider_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (!IsLoaded) return;
        _isSeekingVideo = false;
        VCam.State.VideoSeekSeconds = Math.Round(VideoSeekSlider.Value, 2);
        VCam.State.VideoSeekNonce++;
        PushVirtualCamConfig();
    }

    private void VideoPauseResume_Click(object sender, RoutedEventArgs e)
    {
        VCam.State.VideoPaused = !VCam.State.VideoPaused;
        VideoPauseResumeBtn.Content = VCam.State.VideoPaused ? "Resume" : "Pause";
        PushVirtualCamConfig();
    }

    private void VideoRestart_Click(object sender, RoutedEventArgs e)
    {
        VCam.State.VideoRestartNonce++;
        VCam.State.VideoPaused = false;
        VideoPauseResumeBtn.Content = "Pause";
        PushVirtualCamConfig();
    }

    // ── "What Others See" Preview (opens AppLock Camera via MediaCapture) ────

    private async void PreviewVirtualCamToggle_Click(object sender, RoutedEventArgs e)
    {
        await StartSelectedPreviewModeAsync();
    }

    private async void TestVirtualCamOutput_Click(object sender, RoutedEventArgs e)
    {
        PreviewVirtualCamToggle.IsChecked = true;
        await StartSelectedPreviewModeAsync();
    }

    private async Task<string?> ResolveVirtualCameraDeviceIdAsync()
    {
        // The device node appears a moment after Start, so poll instead of checking once.
        for (int attempt = 0; attempt < 10; attempt++)
        {
            var devices = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
            string cameraName = VCam.ActiveCamera.Name;
            var match = devices.FirstOrDefault(d => d.Name.Contains(cameraName, StringComparison.OrdinalIgnoreCase));
            if (match != null) return match.Id;
            await Task.Delay(200);
        }
        return null;
    }

    // ── Watermarks Editor ────────────────────────────────────────────────────

    private void RefreshWatermarkListAndCanvas()
    {
        WatermarkUndoBtn.IsEnabled = VCam.CanUndo;
        WatermarkRedoBtn.IsEnabled = VCam.CanRedo;

        var layers = VCam.State.Layers;
        WatermarkLayersList.ItemsSource = null;
        WatermarkLayersList.ItemsSource = layers.ToList();

        if (_selectedWatermarkLayer == null || !layers.Any(l => l.Id == _selectedWatermarkLayer.Id))
            _selectedWatermarkLayer = layers.FirstOrDefault();

        if (_selectedWatermarkLayer != null)
            WatermarkLayersList.SelectedItem = layers.FirstOrDefault(l => l.Id == _selectedWatermarkLayer.Id);

        PopulateLayerInspector(_selectedWatermarkLayer);
        RedrawWatermarkCanvas();
    }

    private void PopulateLayerInspector(WatermarkLayer? layer)
    {
        _isLoadingVirtualCamUi = true;
        try
        {
            LayerInspectorPanel.Opacity = layer != null ? 1.0 : 0.45;
            LayerInspectorPanel.IsHitTestVisible = layer != null;
            if (layer == null) return;

            LayerTextBox.IsEnabled = layer.Type != WatermarkLayerType.Image && layer.Type != WatermarkLayerType.Camera;
            LayerTextBox.Text = layer.Type == WatermarkLayerType.DateTime ? layer.DateTimeFormat : layer.Text;
            LayerVisibleCheck.IsChecked = layer.Visible;
            LayerLockCheck.IsChecked = layer.Locked;
            LayerFontCombo.SelectedItem = layer.FontFamily;
            LayerFontSizeSlider.Value = Math.Clamp(layer.FontSize, 10, 96);
            LayerBoldToggle.IsChecked = layer.Bold;
            LayerItalicToggle.IsChecked = layer.Italic;
            LayerPillToggle.IsChecked = layer.PillEnabled;
            LayerShadowToggle.IsChecked = layer.ShadowEnabled;
            LayerTextColorBtn.IsEnabled = layer.Type != WatermarkLayerType.Image && layer.Type != WatermarkLayerType.Camera;
            LayerTextColorSwatch.Background = new SolidColorBrush(TryParseHexColor(layer.ColorHex, out var tc) ? tc : Colors.White);
            LayerXSlider.Value = Math.Clamp(layer.XPercent, 0, 100);
            LayerYSlider.Value = Math.Clamp(layer.YPercent, 0, 100);
            LayerScaleSlider.Value = Math.Clamp(layer.ScalePercent, 2, 50);
            LayerRotationSlider.Value = Math.Clamp(layer.RotationDeg, -180, 180);
            LayerOpacitySlider.Value = Math.Clamp(layer.Opacity, 0.1, 1.0);
            LayerCornerRadiusSlider.Value = Math.Clamp(layer.PillCornerRadius, 0, 200);
            LayerCornerRadiusSlider.IsEnabled = layer.Type == WatermarkLayerType.Camera || layer.Type == WatermarkLayerType.Image || layer.PillEnabled;
            ApplyCamCheck.IsEnabled = layer.Type != WatermarkLayerType.Camera;
            ApplyCamCheck.IsChecked = layer.Type != WatermarkLayerType.Camera && layer.ApplyCamera;
            ApplyPicCheck.IsChecked = layer.ApplyPicture;
            ApplyVidCheck.IsChecked = layer.ApplyVideo;
            ApplyColCheck.IsChecked = layer.ApplyColor;
        }
        finally
        {
            _isLoadingVirtualCamUi = false;
        }
    }

    private void AddWatermarkLayer(WatermarkLayer layer)
    {
        if (VCam.State.Layers.Count >= 10)
        {
            ViewModel.PreviewStatus = "Maximum of 10 watermark layers reached.";
            return;
        }
        VCam.RecordUndoSnapshot();
        layer.ZOrder = VCam.State.Layers.Count;
        VCam.State.Layers.Add(layer);
        _selectedWatermarkLayer = layer;
        PushVirtualCamConfig();
        RefreshWatermarkListAndCanvas();
    }

    private void AddTextWatermark_Click(object sender, RoutedEventArgs e)
    {
        AddWatermarkLayer(new WatermarkLayer
        {
            Name = $"Text {VCam.State.Layers.Count + 1}",
            Type = WatermarkLayerType.Text,
            Text = "AppLock Camera"
        });
    }

    private async void AddImageWatermark_Click(object sender, RoutedEventArgs e)
    {
        if (VCam.State.Layers.Count >= 10) return;
        var picker = new FileOpenPicker();
        foreach (var ext in VirtualCameraStore.SupportedImageExtensions)
            picker.FileTypeFilter.Add(ext);
        if (App.MainWindowInstance != null)
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindowInstance));
        var file = await picker.PickSingleFileAsync();
        if (file == null) return;

        var logo = await VCam.Store.ImportPictureAsync(file.Path, "#00000000", VCam.State.LibraryCapBytes, isWatermarkAsset: true);
        VCam.State.MediaItems.Add(logo);
        AddWatermarkLayer(WatermarkPresets.CreateLogoCorner(logo.StoreFileName));
    }

    private void AddDateTimeWatermark_Click(object sender, RoutedEventArgs e)
    {
        AddWatermarkLayer(WatermarkPresets.CreateTimestamp());
    }

    private void AddPresetWatermark_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem item)
        {
            var layer = item.Tag?.ToString() switch
            {
                "NameTag" => WatermarkPresets.CreateNameTag(),
                "Timestamp" => WatermarkPresets.CreateTimestamp(),
                "Camera" => WatermarkPresets.CreateCameraOverlay(),
                _ => WatermarkPresets.CreateBeRightBack()
            };
            AddWatermarkLayer(layer);
        }
    }

    private void WatermarkUndo_Click(object sender, RoutedEventArgs e)
    {
        if (VCam.Undo()) RefreshVirtualCamUi();
    }

    private void WatermarkRedo_Click(object sender, RoutedEventArgs e)
    {
        if (VCam.Redo()) RefreshVirtualCamUi();
    }

    private void WatermarkFlip_Click(object sender, RoutedEventArgs e)
    {
        if (_isLoadingVirtualCamUi || !IsLoaded) return;
        VCam.State.FlipHorizontal = WatermarkFlipHToggle.IsChecked == true;
        VCam.State.FlipVertical = WatermarkFlipVToggle.IsChecked == true;
        PushVirtualCamConfig();
    }

    private void WatermarkLayersList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingVirtualCamUi || _draggingWatermark) return;
        _selectedWatermarkLayer = WatermarkLayersList.SelectedItem as WatermarkLayer;
        PopulateLayerInspector(_selectedWatermarkLayer);
        RedrawWatermarkCanvas();
    }

    private void MoveWatermarkUp_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string id)
        {
            int idx = VCam.State.Layers.FindIndex(l => l.Id == id);
            if (idx > 0)
            {
                VCam.RecordUndoSnapshot();
                (VCam.State.Layers[idx - 1], VCam.State.Layers[idx]) = (VCam.State.Layers[idx], VCam.State.Layers[idx - 1]);
                PushVirtualCamConfig();
                RefreshWatermarkListAndCanvas();
            }
        }
    }

    private void MoveWatermarkDown_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string id)
        {
            int idx = VCam.State.Layers.FindIndex(l => l.Id == id);
            if (idx >= 0 && idx < VCam.State.Layers.Count - 1)
            {
                VCam.RecordUndoSnapshot();
                (VCam.State.Layers[idx + 1], VCam.State.Layers[idx]) = (VCam.State.Layers[idx], VCam.State.Layers[idx + 1]);
                PushVirtualCamConfig();
                RefreshWatermarkListAndCanvas();
            }
        }
    }

    private void DuplicateWatermark_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string id && VCam.State.Layers.Count < 10)
        {
            var src = VCam.State.Layers.FirstOrDefault(l => l.Id == id);
            if (src == null) return;
            var copy = src.Clone(newId: true);
            copy.Name += " (copy)";
            copy.XPercent = Math.Min(90, copy.XPercent + 4);
            copy.YPercent = Math.Min(90, copy.YPercent + 4);
            AddWatermarkLayer(copy);
        }
    }

    private void DeleteWatermark_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string id)
        {
            var target = VCam.State.Layers.FirstOrDefault(l => l.Id == id);
            if (target == null) return;
            VCam.RecordUndoSnapshot();
            VCam.State.Layers.Remove(target);
            if (_selectedWatermarkLayer?.Id == id) _selectedWatermarkLayer = null;
            PushVirtualCamConfig();
            RefreshWatermarkListAndCanvas();
        }
    }

    private void LayerProperty_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isLoadingVirtualCamUi || !IsLoaded || _selectedWatermarkLayer == null) return;
        if (_selectedWatermarkLayer.Type == WatermarkLayerType.DateTime)
            _selectedWatermarkLayer.DateTimeFormat = LayerTextBox.Text;
        else
            _selectedWatermarkLayer.Text = LayerTextBox.Text;
        PushVirtualCamConfig();
        RedrawWatermarkCanvas();
    }

    private void LayerProperty_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoadingVirtualCamUi || !IsLoaded || _selectedWatermarkLayer == null) return;
        _selectedWatermarkLayer.Visible = LayerVisibleCheck.IsChecked ?? true;
        _selectedWatermarkLayer.Locked = LayerLockCheck.IsChecked ?? false;
        _selectedWatermarkLayer.ApplyCamera = ApplyCamCheck.IsChecked ?? true;
        _selectedWatermarkLayer.ApplyPicture = ApplyPicCheck.IsChecked ?? true;
        _selectedWatermarkLayer.ApplyVideo = ApplyVidCheck.IsChecked ?? true;
        _selectedWatermarkLayer.ApplyColor = ApplyColCheck.IsChecked ?? true;
        PushVirtualCamConfig();
        RedrawWatermarkCanvas();
    }

    private void LayerFontCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingVirtualCamUi || !IsLoaded || _selectedWatermarkLayer == null) return;
        if (LayerFontCombo.SelectedItem is string ff)
        {
            _selectedWatermarkLayer.FontFamily = ff;
            PushVirtualCamConfig();
            RedrawWatermarkCanvas();
        }
    }

    private void LayerStyleToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_isLoadingVirtualCamUi || !IsLoaded || _selectedWatermarkLayer == null) return;
        _selectedWatermarkLayer.Bold = LayerBoldToggle.IsChecked ?? false;
        _selectedWatermarkLayer.Italic = LayerItalicToggle.IsChecked ?? false;
        _selectedWatermarkLayer.PillEnabled = LayerPillToggle.IsChecked ?? false;
        _selectedWatermarkLayer.ShadowEnabled = LayerShadowToggle.IsChecked ?? true;
        PushVirtualCamConfig();
        RedrawWatermarkCanvas();
    }

    private void LayerTextColorFlyout_Opening(object? sender, object e)
    {
        if (_selectedWatermarkLayer == null) return;
        var current = TryParseHexColor(_selectedWatermarkLayer.ColorHex, out var c) ? c : Colors.White;
        _isLoadingVirtualCamUi = true;
        try
        {
            LayerTextColorPicker.Color = current;
        }
        finally
        {
            _isLoadingVirtualCamUi = false;
        }
    }

    private void LayerTextColorPicker_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        if (_isLoadingVirtualCamUi || !IsLoaded || _selectedWatermarkLayer == null) return;
        var c = args.NewColor;
        string hex = $"#FF{c.R:X2}{c.G:X2}{c.B:X2}";
        _selectedWatermarkLayer.ColorHex = hex;
        var brush = new SolidColorBrush(c);
        LayerTextColorSwatch.Background = brush;

        foreach (var child in WatermarkEditorCanvas.Children)
        {
            if (child is Border b && ReferenceEquals(b.Tag, _selectedWatermarkLayer) && b.Child is TextBlock tb)
            {
                tb.Foreground = brush;
                break;
            }
        }

        long now = Environment.TickCount64;
        if (now - _lastCustomColorPushTick >= 50)
        {
            _lastCustomColorPushTick = now;
            PushVirtualCamConfig();
        }
    }

    private void LayerTextColorFlyout_Closed(object? sender, object e)
    {
        if (!IsLoaded || _selectedWatermarkLayer == null) return;
        PushVirtualCamConfig();
    }

    private void LayerSlider_Changed(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_isLoadingVirtualCamUi || _draggingWatermark || !IsLoaded || _selectedWatermarkLayer == null) return;
        _selectedWatermarkLayer.FontSize = LayerFontSizeSlider.Value;
        _selectedWatermarkLayer.XPercent = LayerXSlider.Value;
        _selectedWatermarkLayer.YPercent = LayerYSlider.Value;
        _selectedWatermarkLayer.ScalePercent = LayerScaleSlider.Value;
        _selectedWatermarkLayer.RotationDeg = LayerRotationSlider.Value;
        _selectedWatermarkLayer.Opacity = LayerOpacitySlider.Value;
        _selectedWatermarkLayer.PillCornerRadius = LayerCornerRadiusSlider.Value;
        PushVirtualCamConfig();
        RedrawWatermarkCanvas();
    }

    private static void NormalizeLayerAnchorToTopLeft(WatermarkLayer layer)
    {
        if (layer.Anchor == 0) return;
        int col = layer.Anchor % 3;
        int row = layer.Anchor / 3;
        if (col == 1) layer.XPercent = Math.Round(Math.Clamp(38.0 + layer.XPercent, 0, 95), 1);
        else if (col == 2) layer.XPercent = Math.Round(Math.Clamp(82.0 - layer.XPercent, 0, 95), 1);
        if (row == 1) layer.YPercent = Math.Round(Math.Clamp(44.0 + layer.YPercent, 0, 95), 1);
        else if (row == 2) layer.YPercent = Math.Round(Math.Clamp(92.0 - layer.YPercent, 0, 95), 1);
        layer.Anchor = 0;
    }

    private void WatermarkEditorCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        RedrawWatermarkCanvas();
    }

    private void RedrawWatermarkCanvas()
    {
        WatermarkEditorCanvas.Children.Clear();
        double w = WatermarkEditorCanvas.ActualWidth;
        double h = WatermarkEditorCanvas.ActualHeight;
        if (w <= 10 || h <= 10) return;

        // Rule-of-thirds & safe-margin guide lines
        var guideBrush = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255));
        for (int i = 1; i <= 2; i++)
        {
            WatermarkEditorCanvas.Children.Add(new Line { X1 = w * i / 3.0, Y1 = 0, X2 = w * i / 3.0, Y2 = h, Stroke = guideBrush, StrokeThickness = 1 });
            WatermarkEditorCanvas.Children.Add(new Line { X1 = 0, Y1 = h * i / 3.0, X2 = w, Y2 = h * i / 3.0, Stroke = guideBrush, StrokeThickness = 1 });
        }

        foreach (var layer in VCam.State.Layers)
        {
            NormalizeLayerAnchorToTopLeft(layer);
            if (!layer.Visible) continue;
            bool selected = _selectedWatermarkLayer?.Id == layer.Id;

            bool isCameraPip = layer.Type == WatermarkLayerType.Camera;
            bool cameraPipInactive = isCameraPip && VCam.State.SourceMode == VirtualCameraSourceMode.Camera;
            string display = layer.Type switch
            {
                WatermarkLayerType.DateTime => $"{DateTime.Now.ToShortDateString()} {DateTime.Now:HH:mm:ss}",
                WatermarkLayerType.Image => $"[Logo: {layer.Name}]",
                WatermarkLayerType.Camera => cameraPipInactive ? "📷 Camera PiP (hidden in Camera mode)" : "📷 Camera PiP (live)",
                _ => layer.Text.Replace("{time}", DateTime.Now.ToString("HH:mm:ss"))
                               .Replace("{date}", DateTime.Now.ToShortDateString())
                               .Replace("{computer}", Environment.MachineName)
            };

            var tb = new TextBlock
            {
                Text = string.IsNullOrEmpty(display) ? layer.Name : display,
                FontSize = isCameraPip ? 11 : Math.Max(10, layer.FontSize * (h / 720.0)),
                FontWeight = layer.Bold ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal,
                FontStyle = layer.Italic ? Windows.UI.Text.FontStyle.Italic : Windows.UI.Text.FontStyle.Normal,
                Foreground = new SolidColorBrush(TryParseHexColor(layer.ColorHex, out var tc) ? tc : Colors.White),
                Opacity = cameraPipInactive ? 0.35 : layer.Opacity,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            bool isCircle = (isCameraPip || layer.Type == WatermarkLayerType.Image) && layer.PillCornerRadius >= 180;
            double pipH = isCameraPip ? Math.Max(28, h * (layer.ScalePercent / 100.0)) : double.NaN;
            double pipW = isCameraPip ? (isCircle ? pipH : pipH * (16.0 / 9.0)) : double.NaN;
            double cornerVal = isCameraPip
                ? (isCircle ? pipH * 0.5 : Math.Min(pipH * 0.5, layer.PillCornerRadius * 0.35))
                : (layer.Type == WatermarkLayerType.Image
                    ? (isCircle ? 18 : Math.Min(18, layer.PillCornerRadius * 0.35))
                    : layer.PillCornerRadius);
            var itemBorder = new Border
            {
                Child = tb,
                Width = pipW,
                Height = pipH,
                Padding = isCameraPip ? new Thickness(6, 4, 6, 4) : new Thickness(layer.PillEnabled ? 8 : 2, layer.PillEnabled ? 4 : 1, layer.PillEnabled ? 8 : 2, layer.PillEnabled ? 4 : 1),
                CornerRadius = new CornerRadius(cornerVal),
                Background = isCameraPip
                    ? new SolidColorBrush(Color.FromArgb(cameraPipInactive ? (byte)70 : (byte)150, 30, 58, 138))
                    : (layer.PillEnabled
                        ? new SolidColorBrush(Color.FromArgb((byte)(layer.PillOpacity * 255), 44, 46, 66))
                        : new SolidColorBrush(Colors.Transparent)),
                BorderBrush = selected ? new SolidColorBrush(Colors.DeepSkyBlue) : new SolidColorBrush(Color.FromArgb(80, 255, 255, 255)),
                BorderThickness = new Thickness(1.5),
                ManipulationMode = ManipulationModes.None,
                Tag = layer
            };

            itemBorder.Measure(new Windows.Foundation.Size(w, h));
            double itemW = !double.IsNaN(itemBorder.Width) ? itemBorder.Width : itemBorder.DesiredSize.Width;
            double itemH = !double.IsNaN(itemBorder.Height) ? itemBorder.Height : itemBorder.DesiredSize.Height;
            double maxLeft = Math.Max(0, w - itemW);
            double maxTop = Math.Max(0, h - itemH);
            double px = (Math.Clamp(layer.XPercent, 0, 100) / 100.0) * maxLeft;
            double py = (Math.Clamp(layer.YPercent, 0, 100) / 100.0) * maxTop;
            Canvas.SetLeft(itemBorder, px);
            Canvas.SetTop(itemBorder, py);

            itemBorder.PointerPressed += WatermarkItem_PointerPressed;

            WatermarkEditorCanvas.Children.Add(itemBorder);
        }
    }

    private void UpdateWatermarkSelectionVisuals()
    {
        var selectedBrush = new SolidColorBrush(Colors.DeepSkyBlue);
        var defaultBrush = new SolidColorBrush(Color.FromArgb(80, 255, 255, 255));
        foreach (var child in WatermarkEditorCanvas.Children)
        {
            if (child is Border b && b.Tag is WatermarkLayer l)
            {
                bool sel = _selectedWatermarkLayer?.Id == l.Id;
                b.BorderBrush = sel ? selectedBrush : defaultBrush;
            }
        }
    }

    private void WatermarkItem_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is Border b && b.Tag is WatermarkLayer layer)
        {
            if (!layer.Locked)
            {
                _draggingWatermark = true;
                _draggingBorder = b;
                _watermarkDragStart = e.GetCurrentPoint(WatermarkEditorCanvas).Position;
                _watermarkStartX = layer.XPercent;
                _watermarkStartY = layer.YPercent;
                WatermarkEditorCanvas.CapturePointer(e.Pointer);
            }

            bool selectionChanged = _selectedWatermarkLayer?.Id != layer.Id;
            _selectedWatermarkLayer = layer;
            if (selectionChanged)
            {
                UpdateWatermarkSelectionVisuals();
                PopulateLayerInspector(layer);
                _isLoadingVirtualCamUi = true;
                try
                {
                    WatermarkLayersList.SelectedItem = layer;
                }
                finally
                {
                    _isLoadingVirtualCamUi = false;
                }
            }

            e.Handled = true;
        }
    }

    private void WatermarkCanvas_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_draggingWatermark || _selectedWatermarkLayer == null || _draggingBorder == null) return;
        double w = WatermarkEditorCanvas.ActualWidth;
        double h = WatermarkEditorCanvas.ActualHeight;
        if (w <= 10 || h <= 10) return;

        var pos = e.GetCurrentPoint(WatermarkEditorCanvas).Position;
        double itemW = _draggingBorder.ActualWidth > 0 ? _draggingBorder.ActualWidth : (!double.IsNaN(_draggingBorder.Width) ? _draggingBorder.Width : 0);
        double itemH = _draggingBorder.ActualHeight > 0 ? _draggingBorder.ActualHeight : (!double.IsNaN(_draggingBorder.Height) ? _draggingBorder.Height : 0);
        double maxLeft = Math.Max(0, w - itemW);
        double maxTop = Math.Max(0, h - itemH);
        double travelX = maxLeft > 1 ? maxLeft : 1;
        double travelY = maxTop > 1 ? maxTop : 1;

        double nx = Math.Clamp(_watermarkStartX + ((pos.X - _watermarkDragStart.X) / travelX) * 100.0, 0, 100);
        double ny = Math.Clamp(_watermarkStartY + ((pos.Y - _watermarkDragStart.Y) / travelY) * 100.0, 0, 100);

        bool altDown = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (!altDown)
        {
            double[] snaps = [0, 4, 33.3, 50, 66.6, 96, 100];
            foreach (double s in snaps)
            {
                if (Math.Abs(nx - s) < 2.0) { nx = s; break; }
            }
            foreach (double s in snaps)
            {
                if (Math.Abs(ny - s) < 2.0) { ny = s; break; }
            }
        }

        double rx = Math.Round(nx, 1);
        double ry = Math.Round(ny, 1);
        _selectedWatermarkLayer.XPercent = rx;
        _selectedWatermarkLayer.YPercent = ry;

        if (_draggingBorder.Parent == null)
        {
            _draggingBorder = WatermarkEditorCanvas.Children
                .OfType<Border>()
                .FirstOrDefault(b => ReferenceEquals(b.Tag, _selectedWatermarkLayer));
            if (_draggingBorder == null) return;
        }

        Canvas.SetLeft(_draggingBorder, (rx / 100.0) * maxLeft);
        Canvas.SetTop(_draggingBorder, (ry / 100.0) * maxTop);

        _isLoadingVirtualCamUi = true;
        try
        {
            LayerXSlider.Value = rx;
            LayerYSlider.Value = ry;
        }
        finally
        {
            _isLoadingVirtualCamUi = false;
        }

        long now = Environment.TickCount64;
        if (now - _lastWatermarkDragPushTick >= 50)
        {
            _lastWatermarkDragPushTick = now;
            PushVirtualCamConfig();
        }
        e.Handled = true;
    }

    private void WatermarkCanvas_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_draggingWatermark) return;
        _draggingWatermark = false;
        _draggingBorder = null;
        try { WatermarkEditorCanvas.ReleasePointerCapture(e.Pointer); } catch { }
        PushVirtualCamConfig();
        e.Handled = true;
    }

    private void WatermarkCanvas_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_selectedWatermarkLayer == null || _selectedWatermarkLayer.Locked) return;
        double step = 1.0;
        switch (e.Key)
        {
            case VirtualKey.Left: _selectedWatermarkLayer.XPercent = Math.Max(0, _selectedWatermarkLayer.XPercent - step); break;
            case VirtualKey.Right: _selectedWatermarkLayer.XPercent = Math.Min(100, _selectedWatermarkLayer.XPercent + step); break;
            case VirtualKey.Up: _selectedWatermarkLayer.YPercent = Math.Max(0, _selectedWatermarkLayer.YPercent - step); break;
            case VirtualKey.Down: _selectedWatermarkLayer.YPercent = Math.Min(100, _selectedWatermarkLayer.YPercent + step); break;
            default: return;
        }
        e.Handled = true;
        PopulateLayerInspector(_selectedWatermarkLayer);
        PushVirtualCamConfig();
        RedrawWatermarkCanvas();
    }
}
