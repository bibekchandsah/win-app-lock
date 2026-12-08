using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AppLock.Camera.Preview;
using AppLock.ViewModels.Camera;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Graphics.Imaging;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;

namespace AppLock.Views;

public sealed partial class CameraPage : Page
{
    public CameraPageViewModel ViewModel { get; }
    private CameraPreviewService? _previewService;
    private MediaFrameReader? _frameReader;
    private WriteableBitmap? _writeableBitmap;
    private int _wbWidth;
    private int _wbHeight;
    private SoftwareBitmap? _pendingBitmap;
    private int _frameScheduled;
    private bool _isStoppingPreview;
    private bool _isPopulatingFormats;
    private bool _pipDragging;
    private Windows.Foundation.Point _pipDragStart;
    private double _pipStartOffsetX;
    private double _pipStartOffsetY;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _accessSyncTimer;
    private bool _isSyncingAccess;

    public CameraPage()
    {
        ViewModel = new CameraPageViewModel();
        InitializeComponent();
        Loaded += CameraPage_Loaded;
        Unloaded += CameraPage_Unloaded;
    }

    private async void CameraPage_Loaded(object sender, RoutedEventArgs e)
    {
        if (_previewService == null)
        {
            _previewService = new CameraPreviewService(DispatcherQueue);
            _previewService.StateChanged += PreviewService_StateChanged;
            _previewService.Error += PreviewService_Error;
            ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        }

        await ViewModel.LoadAsync();
        await LoadFormatsAsync();
        ApplyPreviewMirror();
        if (ViewModel.ShowGrid)
            DrawGrid(force: true);
        InitVirtualCamUi();

        if (_accessSyncTimer == null)
        {
            _accessSyncTimer = DispatcherQueue.CreateTimer();
            _accessSyncTimer.Interval = TimeSpan.FromSeconds(1);
            _accessSyncTimer.IsRepeating = true;
            _accessSyncTimer.Tick += async (_, _) =>
            {
                if (_isSyncingAccess) return;
                _isSyncingAccess = true;
                try { await ViewModel.LoadAccessAsync(); }
                finally { _isSyncingAccess = false; }
            };
        }
        _accessSyncTimer.Start();
    }

    private async void CameraPage_Unloaded(object sender, RoutedEventArgs e)
    {
        _accessSyncTimer?.Stop();
        CleanupVirtualCamUi();
        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        await StopPreviewInternalAsync();
        if (_previewService != null)
        {
            _previewService.StateChanged -= PreviewService_StateChanged;
            _previewService.Error -= PreviewService_Error;
            _previewService.Dispose();
            _previewService = null;
        }
        ViewModel?.Dispose();
    }

    private async void ViewModel_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ViewModel.SelectedCamera))
        {
            _ = LoadFormatsAsync();
        }
        else if (e.PropertyName == nameof(ViewModel.PreviewMirror))
        {
            ApplyPreviewMirror();
        }
        else if (e.PropertyName == nameof(ViewModel.ShowGrid))
        {
            if (ViewModel.ShowGrid)
                DrawGrid(force: true);
            else
                GridOverlay?.Children.Clear();
        }
        else if (e.PropertyName == nameof(ViewModel.CameraAccessEnabled) && !ViewModel.CameraAccessEnabled)
        {
            await StopPreviewInternalAsync();
            ViewModel.PreviewStatus = "Camera access is disabled";
        }
    }

    private async Task LoadFormatsAsync()
    {
        if (_previewService == null || ViewModel.SelectedCamera == null)
        {
            _isPopulatingFormats = true;
            try
            {
                ViewModel.AvailableFormats.Clear();
                ViewModel.SelectedFormat = null;
            }
            finally { _isPopulatingFormats = false; }
            return;
        }

        var formats = await _previewService.GetSupportedFormatsAsync(ViewModel.SelectedCamera.Id);
        _isPopulatingFormats = true;
        try
        {
            ViewModel.AvailableFormats.Clear();
            foreach (var fmt in formats)
            {
                ViewModel.AvailableFormats.Add(fmt);
            }

            // Default to 720p@30fps if available, otherwise highest supported format
            ViewModel.SelectedFormat = formats.FirstOrDefault(f => f.Width == 1280 && f.Height == 720)
                ?? formats.FirstOrDefault();
        }
        finally
        {
            _isPopulatingFormats = false;
        }
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        if (Frame.CanGoBack)
            Frame.GoBack();
        else
            Frame.Navigate(typeof(OthersPage));
    }

    private async void RestartCamera_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.PreviewRunning)
        {
            await StopPreviewInternalAsync();
        }
        await ViewModel.RestartCameraAsync();
        await LoadFormatsAsync();
    }

    private void OpenWindowsCameraSettings_Click(object sender, RoutedEventArgs e)
    {
        _ = Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:camera"));
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.LoadCamerasAsync(forceRefresh: true);
    }

    private void ResetImageSection_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ResetImageSection();
    }

    private void ResetExposureSection_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ResetExposureSection();
    }

    private void ResetFocusSection_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ResetFocusSection();
    }

    private void ResetZoomSection_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ResetZoomSection();
    }

    private void FillLightToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch toggle)
        {
            if (toggle.IsOn)
            {
                // Start Ring Light with camera fill light preset
                Services.ServiceContainer.SetRingLightEnabled(true);
            }
            else
            {
                // Stop Ring Light
                Services.ServiceContainer.SetRingLightEnabled(false);
            }
        }
    }

    private void ConfigureRingLight_Click(object sender, RoutedEventArgs e)
    {
        // Navigate to Ring Light settings page
        Frame.Navigate(typeof(RingLightPage));
    }

    // Preview methods
    private async void StartPreview_Click(object sender, RoutedEventArgs e)
    {
        await StartSelectedPreviewModeAsync();
    }

    private async Task StartSelectedPreviewModeAsync()
    {
        if (_previewService == null)
            return;

        bool previewVirtualCam = PreviewVirtualCamToggle?.IsChecked == true;
        string? targetDeviceId = ViewModel.SelectedCamera?.Id;
        Windows.Media.MediaProperties.VideoEncodingProperties? targetFormat = ViewModel.SelectedFormat?.Properties;

        if (previewVirtualCam)
        {
            if (!VCam.IsVirtualCameraRunning)
            {
                PushVirtualCamConfig();
                var (started, msg) = await VCam.StartVirtualCameraAsync();
                if (!started)
                {
                    ViewModel.PreviewStatus = msg;
                    PreviewVirtualCamToggle!.IsChecked = false;
                    return;
                }
                await Task.Delay(250);
            }
            targetDeviceId = await ResolveVirtualCameraDeviceIdAsync();
            targetFormat = null;
            if (string.IsNullOrEmpty(targetDeviceId))
            {
                ViewModel.PreviewStatus = "AppLock Camera is not visible yet. Try again in a moment.";
                return;
            }
        }
        else
        {
            if (ViewModel.SelectedCamera == null)
                return;

            if (!ViewModel.CameraAccessEnabled)
            {
                ViewModel.PreviewStatus = "Camera access is disabled";
                return;
            }
        }

        bool isVirtualCam = previewVirtualCam ||
            (ViewModel.SelectedCamera?.Name.Contains("AppLock Camera", StringComparison.OrdinalIgnoreCase) ?? false);

        try
        {
            await StopPreviewInternalAsync();
            ViewModel.PreviewStatus = previewVirtualCam ? "Starting AppLock Camera preview..." : "Starting preview...";

            var success = await _previewService.StartPreviewAsync(targetDeviceId!, targetFormat, preferSharedReadOnly: isVirtualCam);

            if (success)
            {
                var mediaCapture = _previewService.GetMediaCapture();
                var frameSource = mediaCapture?.FrameSources.Values.FirstOrDefault(
                        fs => fs.Info.SourceKind == Windows.Media.Capture.Frames.MediaFrameSourceKind.Color)
                    ?? mediaCapture?.FrameSources.Values.FirstOrDefault();
                if (frameSource != null)
                {
                    if (isVirtualCam)
                    {
                        try
                        {
                            uint reqW = (uint)VCam.State.OutputWidth;
                            uint reqH = (uint)VCam.State.OutputHeight;
                            double reqFps = VCam.State.OutputFps;
                            var bestFmt = frameSource.SupportedFormats
                                .Where(f => f.VideoFormat.Width == reqW && f.VideoFormat.Height == reqH)
                                .OrderBy(f => Math.Abs((f.FrameRate.Denominator > 0 ? (double)f.FrameRate.Numerator / f.FrameRate.Denominator : 30) - reqFps))
                                .FirstOrDefault()
                                ?? frameSource.SupportedFormats.FirstOrDefault(f => f.VideoFormat.Width == reqW && f.VideoFormat.Height == reqH);
                            if (bestFmt != null)
                                await frameSource.SetFormatAsync(bestFmt);
                        }
                        catch { }
                    }

                    ViewModel.PreviewRunning = true;
                    ViewModel.PreviewStatus = "Preview running";

                    _writeableBitmap = null;
                    _wbWidth = 0;
                    _wbHeight = 0;

                    try
                    {
                        _frameReader = await mediaCapture!.CreateFrameReaderAsync(
                            frameSource, MediaEncodingSubtypes.Bgra8);
                    }
                    catch
                    {
                        _frameReader = await mediaCapture!.CreateFrameReaderAsync(frameSource);
                    }

                    _frameReader.FrameArrived += FrameReader_FrameArrived;
                    var startStatus = await _frameReader.StartAsync();
                    if (startStatus != MediaFrameReaderStartStatus.Success && !isVirtualCam)
                    {
                        // Retry in SharedReadOnly mode if ExclusiveControl fails to start frame reader
                        await StopPreviewInternalAsync();
                        if (await _previewService.StartPreviewAsync(targetDeviceId!, targetFormat, preferSharedReadOnly: true))
                        {
                            mediaCapture = _previewService.GetMediaCapture();
                            frameSource = mediaCapture?.FrameSources.Values.FirstOrDefault(
                                    fs => fs.Info.SourceKind == Windows.Media.Capture.Frames.MediaFrameSourceKind.Color)
                                ?? mediaCapture?.FrameSources.Values.FirstOrDefault();
                            if (frameSource != null)
                            {
                                ViewModel.PreviewRunning = true;
                                ViewModel.PreviewStatus = "Preview running";
                                _frameReader = await mediaCapture!.CreateFrameReaderAsync(frameSource, MediaEncodingSubtypes.Bgra8);
                                _frameReader.FrameArrived += FrameReader_FrameArrived;
                                startStatus = await _frameReader.StartAsync();
                            }
                        }
                    }

                    if (startStatus != MediaFrameReaderStartStatus.Success)
                    {
                        await StopPreviewInternalAsync();
                        ViewModel.PreviewStatus = $"Failed to start preview ({startStatus})";
                        return;
                    }

                    ApplyPreviewMirror();
                    DrawGrid();
                    UpdatePipVisibility();
                }
                else
                {
                    await _previewService.StopPreviewAsync();
                    ViewModel.PreviewRunning = false;
                    ViewModel.PreviewStatus = "No video preview stream available";
                }
            }
            else
            {
                ViewModel.PreviewRunning = false;
                if (string.IsNullOrEmpty(ViewModel.PreviewStatus) || ViewModel.PreviewStatus == "Starting preview...")
                {
                    ViewModel.PreviewStatus = "Failed to start preview";
                }
            }
        }
        catch (Exception ex)
        {
            await StopPreviewInternalAsync();
            ViewModel.PreviewStatus = $"Error: {ex.Message}";
        }
    }

    private async void StopPreview_Click(object sender, RoutedEventArgs e)
    {
        await StopPreviewInternalAsync();
    }

    private async Task StopPreviewInternalAsync()
    {
        if (_isStoppingPreview)
            return;

        _isStoppingPreview = true;
        try
        {
            if (_frameReader != null)
            {
                _frameReader.FrameArrived -= FrameReader_FrameArrived;
                try { await _frameReader.StopAsync(); } catch { }
                try { _frameReader.Dispose(); } catch { }
                _frameReader = null;
            }

            try
            {
                if (PreviewImage != null)
                    PreviewImage.Source = null;
                if (PipPreviewImage != null)
                    PipPreviewImage.Source = null;
            }
            catch { }

            Interlocked.Exchange(ref _pendingBitmap, null)?.Dispose();
            Interlocked.Exchange(ref _frameScheduled, 0);

            _writeableBitmap = null;
            _wbWidth = 0;
            _wbHeight = 0;

            if (_previewService != null)
            {
                await _previewService.StopPreviewAsync();
            }

            ViewModel.PreviewRunning = false;
            ViewModel.PreviewStatus = "";
            UpdatePipVisibility();
        }
        finally
        {
            _isStoppingPreview = false;
        }
    }

    private void FrameReader_FrameArrived(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
    {
        if (_isStoppingPreview) return;
        // Skip frame decode/conversion if the UI thread is still presenting the previous frame
        if (Interlocked.CompareExchange(ref _frameScheduled, 1, 0) != 0) return;

        using var frame = sender.TryAcquireLatestFrame();
        var rawBitmap = frame?.VideoMediaFrame?.SoftwareBitmap;
        if (rawBitmap == null || rawBitmap.PixelWidth <= 0 || rawBitmap.PixelHeight <= 0)
        {
            Interlocked.Exchange(ref _frameScheduled, 0);
            return;
        }

        SoftwareBitmap displayBitmap;
        try
        {
            displayBitmap = (rawBitmap.BitmapPixelFormat == BitmapPixelFormat.Bgra8
                && rawBitmap.BitmapAlphaMode == BitmapAlphaMode.Premultiplied)
                ? SoftwareBitmap.Copy(rawBitmap)
                : SoftwareBitmap.Convert(rawBitmap, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
        }
        catch
        {
            Interlocked.Exchange(ref _frameScheduled, 0);
            return;
        }

        Interlocked.Exchange(ref _pendingBitmap, displayBitmap)?.Dispose();

        if (!DispatcherQueue.TryEnqueue(() =>
            {
                try
                {
                    var bmp = Interlocked.Exchange(ref _pendingBitmap, null);
                    if (bmp != null)
                    {
                        using (bmp)
                        {
                            if (!_isStoppingPreview && ViewModel.PreviewRunning && PreviewImage != null)
                            {
                                if (_writeableBitmap == null || _wbWidth != bmp.PixelWidth || _wbHeight != bmp.PixelHeight)
                                {
                                    _wbWidth = bmp.PixelWidth;
                                    _wbHeight = bmp.PixelHeight;
                                    _writeableBitmap = new WriteableBitmap(_wbWidth, _wbHeight);
                                    PreviewImage.Source = _writeableBitmap;
                                    if (PipPreviewImage != null)
                                        PipPreviewImage.Source = _writeableBitmap;
                                }

                                bmp.CopyToBuffer(_writeableBitmap.PixelBuffer);
                                _writeableBitmap.Invalidate();
                            }
                        }
                    }
                }
                catch { }
                finally
                {
                    Interlocked.Exchange(ref _frameScheduled, 0);
                }
            }))
        {
            Interlocked.Exchange(ref _frameScheduled, 0);
        }
    }

    private async void Snapshot_Click(object sender, RoutedEventArgs e)
    {
        if (_previewService == null || !_previewService.IsRunning)
            return;

        ViewModel.PreviewStatus = "Taking snapshot...";
        
        var snapshotFolder = string.IsNullOrEmpty(Services.ServiceContainer.Settings.Camera.SnapshotFolder)
            ? null
            : Services.ServiceContainer.Settings.Camera.SnapshotFolder;

        var filePath = await _previewService.TakeSnapshotAsync(snapshotFolder);

        if (filePath != null)
        {
            ViewModel.PreviewStatus = "Snapshot saved";
            await Task.Delay(2000);
            ViewModel.PreviewStatus = "Preview running";
        }
        else
        {
            ViewModel.PreviewStatus = "Snapshot failed";
            await Task.Delay(2000);
            ViewModel.PreviewStatus = "Preview running";
        }
    }

    private void MirrorToggle_Checked(object sender, RoutedEventArgs e)
    {
        ViewModel.PreviewMirror = true;
        ApplyPreviewMirror();
    }

    private void MirrorToggle_Unchecked(object sender, RoutedEventArgs e)
    {
        ViewModel.PreviewMirror = false;
        ApplyPreviewMirror();
    }

    private void ApplyPreviewMirror()
    {
        var scaleX = ViewModel.PreviewMirror ? -1 : 1;
        if (PreviewImage != null)
        {
            PreviewImage.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
            PreviewImage.RenderTransform = new ScaleTransform { ScaleX = scaleX };
        }
        if (PipPreviewImage != null)
        {
            PipPreviewImage.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
            PipPreviewImage.RenderTransform = new ScaleTransform { ScaleX = scaleX };
        }
    }

    private void PageScrollViewer_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        UpdatePipVisibility();
    }

    private void UpdatePipVisibility()
    {
        if (PipPreviewPopup == null || PageScrollViewer == null)
            return;

        bool show = ViewModel.PreviewRunning && PageScrollViewer.VerticalOffset > 360;
        var targetVis = show ? Visibility.Visible : Visibility.Collapsed;
        if (PipPreviewPopup.Visibility != targetVis)
        {
            PipPreviewPopup.Visibility = targetVis;
        }
    }

    private void ScrollToTop_Click(object sender, RoutedEventArgs e)
    {
        PageScrollViewer?.ChangeView(null, 0, null);
    }

    private void PipPreview_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint(PipPreviewPopup).Properties.IsLeftButtonPressed)
            return;

        _pipDragging = true;
        _pipDragStart = e.GetCurrentPoint(RootGrid).Position;
        _pipStartOffsetX = PipTranslateTransform.X;
        _pipStartOffsetY = PipTranslateTransform.Y;
        PipPreviewPopup.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void PipPreview_PointerMoved(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (!_pipDragging || RootGrid == null || PipPreviewPopup == null)
            return;

        var current = e.GetCurrentPoint(RootGrid).Position;
        double dx = current.X - _pipDragStart.X;
        double dy = current.Y - _pipDragStart.Y;

        double minX = -(RootGrid.ActualWidth - PipPreviewPopup.ActualWidth - 48);
        double maxX = 16;
        double minY = -(RootGrid.ActualHeight - PipPreviewPopup.ActualHeight - 48);
        double maxY = 16;

        PipTranslateTransform.X = Math.Clamp(_pipStartOffsetX + dx, Math.Min(minX, 0), maxX);
        PipTranslateTransform.Y = Math.Clamp(_pipStartOffsetY + dy, Math.Min(minY, 0), maxY);
        e.Handled = true;
    }

    private void PipPreview_PointerReleased(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (!_pipDragging) return;
        _pipDragging = false;
        PipPreviewPopup?.ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void PipPreview_PointerCaptureLost(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        _pipDragging = false;
    }

    private void GridToggle_Checked(object sender, RoutedEventArgs e)
    {
        ViewModel.ShowGrid = true;
        DrawGrid(force: true);
    }

    private void GridToggle_Unchecked(object sender, RoutedEventArgs e)
    {
        ViewModel.ShowGrid = false;
        GridOverlay?.Children.Clear();
    }

    private void GridOverlay_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        DrawGrid();
    }

    private void DrawGrid(bool force = false)
    {
        if (GridOverlay == null || (!force && !ViewModel.ShowGrid))
            return;

        GridOverlay.Children.Clear();

        var width = GridOverlay.ActualWidth > 0 ? GridOverlay.ActualWidth : PreviewContainer.ActualWidth;
        var height = GridOverlay.ActualHeight > 0 ? GridOverlay.ActualHeight : PreviewContainer.ActualHeight;

        if (width == 0 || height == 0)
            return;

        // Draw rule of thirds grid
        var brush = new SolidColorBrush(Colors.White) { Opacity = 0.3 };
        var thickness = 1.0;

        // Vertical lines
        AddGridLine(width / 3, 0, width / 3, height, brush, thickness);
        AddGridLine(2 * width / 3, 0, 2 * width / 3, height, brush, thickness);

        // Horizontal lines
        AddGridLine(0, height / 3, width, height / 3, brush, thickness);
        AddGridLine(0, 2 * height / 3, width, 2 * height / 3, brush, thickness);
    }

    private void AddGridLine(double x1, double y1, double x2, double y2, Brush stroke, double thickness)
    {
        var line = new Line
        {
            X1 = x1,
            Y1 = y1,
            X2 = x2,
            Y2 = y2,
            Stroke = stroke,
            StrokeThickness = thickness
        };
        GridOverlay.Children.Add(line);
    }

    private async void FormatSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isPopulatingFormats || !ViewModel.PreviewRunning || ViewModel.SelectedFormat == null)
            return;

        // Restart preview with new format
        await StopPreviewInternalAsync();
        await Task.Delay(100);
        StartPreview_Click(sender, e);
    }

    private void PreviewService_StateChanged(object? sender, PreviewStateChangedEventArgs e)
    {
        // Handle state changes if needed
    }

    private void PreviewService_Error(object? sender, string message)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            ViewModel.PreviewStatus = $"Error: {message}";
        });
    }

    // Profile handlers
    private async void ProfileSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.RemovedItems.Count == 0)
            return;

        if (ViewModel.SelectedProfile != null)
        {
            await ViewModel.ApplyProfileAsync(ViewModel.SelectedProfile);
        }
    }

    private async void SaveProfile_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.SaveCurrentProfileAsync();
    }

    private async void SaveProfileAs_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = this.XamlRoot,
            Title = "Save profile as",
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };

        var textBox = new TextBox
        {
            PlaceholderText = "Profile name",
            Text = "My Profile"
        };

        dialog.Content = textBox;

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(textBox.Text))
        {
            await ViewModel.SaveProfileAsAsync(textBox.Text);
        }
    }

    private void ProfileMenu_Click(object sender, RoutedEventArgs e)
    {
        // Flyout will open automatically
    }

    private async void RenameProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedProfile == null || ViewModel.SelectedProfile.IsPreset)
            return;

        var dialog = new ContentDialog
        {
            XamlRoot = this.XamlRoot,
            Title = "Rename profile",
            PrimaryButtonText = "Rename",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };

        var textBox = new TextBox
        {
            Text = ViewModel.SelectedProfile.Name
        };

        dialog.Content = textBox;

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(textBox.Text))
        {
            ViewModel.RenameProfile(ViewModel.SelectedProfile, textBox.Text);
        }
    }

    private async void DeleteProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedProfile == null || ViewModel.SelectedProfile.IsPreset)
            return;

        var dialog = new ContentDialog
        {
            XamlRoot = this.XamlRoot,
            Title = "Delete profile",
            Content = $"Are you sure you want to delete '{ViewModel.SelectedProfile.Name}'?",
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            ViewModel.DeleteProfile(ViewModel.SelectedProfile);
        }
    }

    private void SetDefaultProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedProfile != null)
        {
            ViewModel.SetDefaultProfile(ViewModel.SelectedProfile);
        }
    }

    private void ResetAllProfiles_Click(object sender, RoutedEventArgs e)
    {
        // Reset all properties to defaults
        ViewModel.ResetImageSection();
        ViewModel.ResetExposureSection();
        ViewModel.ResetFocusSection();
        ViewModel.ResetZoomSection();
    }
}
