using System;
using System.Threading.Tasks;
using AppLock.Camera.Preview;
using AppLock.ViewModels.Camera;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace AppLock.Views;

public sealed partial class CameraPage : Page
{
    public CameraPageViewModel ViewModel { get; }
    private CameraPreviewService? _previewService;
    private MediaPlayer? _mediaPlayer;

    public CameraPage()
    {
        ViewModel = new CameraPageViewModel();
        InitializeComponent();
        Loaded += CameraPage_Loaded;
        Unloaded += CameraPage_Unloaded;
    }

    private async void CameraPage_Loaded(object sender, RoutedEventArgs e)
    {
        _previewService = new CameraPreviewService(DispatcherQueue);
        _previewService.StateChanged += PreviewService_StateChanged;
        _previewService.Error += PreviewService_Error;

        await ViewModel.LoadAsync();
    }

    private async void CameraPage_Unloaded(object sender, RoutedEventArgs e)
    {
        await StopPreviewInternalAsync();
        _previewService?.Dispose();
        _previewService = null;
        ViewModel?.Dispose();
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        if (Frame.CanGoBack)
            Frame.GoBack();
        else
            Frame.Navigate(typeof(OthersPage));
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
        if (ViewModel.SelectedCamera == null || _previewService == null)
            return;

        ViewModel.PreviewStatus = "Starting preview...";
        
        var success = await _previewService.StartPreviewAsync(
            ViewModel.SelectedCamera.Id,
            ViewModel.SelectedFormat?.Properties);

        if (success)
        {
            var mediaCapture = _previewService.GetMediaCapture();
            if (mediaCapture != null)
            {
                _mediaPlayer = new MediaPlayer();
                var frameSource = mediaCapture.FrameSources.Values.FirstOrDefault();
                if (frameSource != null)
                {
                    _mediaPlayer.Source = MediaSource.CreateFromMediaFrameSource(frameSource);
                    _mediaPlayer.Play();
                    PreviewPlayer.SetMediaPlayer(_mediaPlayer);

                    ApplyPreviewMirror();
                    ViewModel.PreviewRunning = true;
                    ViewModel.PreviewStatus = "Preview running";
                }
            }
        }
        else
        {
            ViewModel.PreviewStatus = "Failed to start preview";
        }
    }

    private async void StopPreview_Click(object sender, RoutedEventArgs e)
    {
        await StopPreviewInternalAsync();
    }

    private async Task StopPreviewInternalAsync()
    {
        if (_previewService != null)
        {
            await _previewService.StopPreviewAsync();
        }

        _mediaPlayer?.Pause();
        _mediaPlayer?.Dispose();
        _mediaPlayer = null;

        ViewModel.PreviewRunning = false;
        ViewModel.PreviewStatus = "";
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
        ApplyPreviewMirror();
    }

    private void MirrorToggle_Unchecked(object sender, RoutedEventArgs e)
    {
        ApplyPreviewMirror();
    }

    private void ApplyPreviewMirror()
    {
        if (PreviewPlayer == null)
            return;

        var scaleX = ViewModel.PreviewMirror ? -1 : 1;
        PreviewPlayer.RenderTransform = new ScaleTransform { ScaleX = scaleX };
    }

    private void GridToggle_Checked(object sender, RoutedEventArgs e)
    {
        DrawGrid();
    }

    private void GridToggle_Unchecked(object sender, RoutedEventArgs e)
    {
        GridOverlay?.Children.Clear();
    }

    private void DrawGrid()
    {
        if (GridOverlay == null || !ViewModel.ShowGrid)
            return;

        GridOverlay.Children.Clear();

        var width = PreviewContainer.ActualWidth;
        var height = PreviewContainer.ActualHeight;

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
        if (!ViewModel.PreviewRunning || ViewModel.SelectedFormat == null)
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
