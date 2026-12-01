using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using AppLock.Camera;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Win32;
using Windows.Media.Capture;

namespace AppLock.Views;

public sealed partial class CameraSpikeDebugPage : Page
{
    public CameraSpikeDebugViewModel ViewModel { get; }

    public CameraSpikeDebugPage()
    {
        this.InitializeComponent();
        ViewModel = new CameraSpikeDebugViewModel();
    }

    private async void EnumerateCameras_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.EnumerateCamerasAsync();
    }

    private async void TestSelected_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.TestSelectedCameraAsync();
    }

    private async void TestPrivacySwitch_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.TestPrivacySwitchAsync();
    }

    private async void ExportResults_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.ExportResultsAsync();
    }
}

public partial class CameraSpikeDebugViewModel : ObservableObject
{
    private readonly CameraEnumerator _enumerator = new();
    private readonly List<TestResult> _testResults = new();

    [ObservableProperty]
    private ObservableCollection<CameraInfo> _cameras = new();

    [ObservableProperty]
    private CameraInfo? _selectedCamera;

    [ObservableProperty]
    private string _status = "Click 'Enumerate Cameras' to start";

    [ObservableProperty]
    private string _capabilities = "";

    public bool HasSelectedCamera => SelectedCamera != null;

    partial void OnSelectedCameraChanged(CameraInfo? value)
    {
        OnPropertyChanged(nameof(HasSelectedCamera));
    }

    public async Task EnumerateCamerasAsync()
    {
        try
        {
            Status = "Enumerating cameras...";
            var cameras = await _enumerator.EnumerateAsync();
            
            Cameras.Clear();
            foreach (var camera in cameras)
            {
                Cameras.Add(camera);
            }

            Status = $"Found {cameras.Count} camera(s). Select one to test.";
            Capabilities = "";
        }
        catch (Exception ex)
        {
            Status = $"Error: {ex.Message}";
        }
    }

    public async Task TestSelectedCameraAsync()
    {
        if (SelectedCamera == null) return;

        try
        {
            Status = $"Testing {SelectedCamera.Name}...\nThis works even while other apps use the camera.";
            
            var caps = await _enumerator.GetCapabilitiesAsync(SelectedCamera.Id);
            
            if (!string.IsNullOrEmpty(caps.Error))
            {
                Status = $"Error: {caps.Error}";
                return;
            }

            // Build capabilities report
            var sb = new StringBuilder();
            sb.AppendLine($"Camera: {SelectedCamera.Name}");
            sb.AppendLine($"Device ID: {SelectedCamera.Id}");
            sb.AppendLine($"Path: {SelectedCamera.DeviceInstancePath}");
            sb.AppendLine();

            AppendCapability(sb, "Brightness", caps.Brightness);
            AppendCapability(sb, "Contrast", caps.Contrast);
            AppendCapability(sb, "Saturation", caps.Saturation);
            AppendCapability(sb, "Hue", caps.Hue);
            AppendCapability(sb, "Sharpness", caps.Sharpness);
            AppendCapability(sb, "Gamma", caps.Gamma);
            AppendCapability(sb, "Gain", caps.Gain);
            AppendCapability(sb, "Backlight Comp", caps.BacklightCompensation);
            AppendCapability(sb, "White Balance", caps.WhiteBalance);
            AppendCapability(sb, "Exposure", caps.Exposure);
            AppendCapability(sb, "Exposure Comp", caps.ExposureCompensation);
            AppendCapability(sb, "Focus", caps.Focus);
            AppendCapability(sb, "Zoom", caps.Zoom);
            AppendCapability(sb, "Pan", caps.Pan);
            AppendCapability(sb, "Tilt", caps.Tilt);
            AppendCapability(sb, "Roll", caps.Roll);
            AppendCapability(sb, "Flash", caps.Flash);
            AppendCapability(sb, "Torch", caps.Torch);

            if (caps.SupportedFormats.Any())
            {
                sb.AppendLine();
                sb.AppendLine("Supported Formats (sample):");
                foreach (var format in caps.SupportedFormats)
                {
                    sb.AppendLine($"  {format}");
                }
            }

            Capabilities = sb.ToString();
            Status = $"✓ Tested {SelectedCamera.Name}. Try adjusting brightness in Windows Camera and test again.";

            // Store result
            _testResults.Add(new TestResult
            {
                CameraName = SelectedCamera.Name,
                DevicePath = SelectedCamera.DeviceInstancePath,
                Capabilities = caps,
                Timestamp = DateTime.Now
            });
        }
        catch (Exception ex)
        {
            Status = $"Error testing camera: {ex.Message}";
            Capabilities = "";
        }
    }

    private void AppendCapability(StringBuilder sb, string name, ControlCapability cap)
    {
        if (!cap.Supported)
        {
            sb.AppendLine($"{name,-20}: Not supported");
            return;
        }

        var range = cap.Step > 0 ? $"[{cap.Min:F0}..{cap.Max:F0} step {cap.Step:F0}]" : "[read-only]";
        var auto = cap.SupportsAuto ? " Auto✓" : "";
        var modes = cap.SupportedModes.Any() ? $" Modes: {string.Join(", ", cap.SupportedModes)}" : "";
        sb.AppendLine($"{name,-20}: {range} default={cap.Default:F0}{auto}{modes}");
    }

    public async Task TestPrivacySwitchAsync()
    {
        try
        {
            Status = "Testing privacy switch...\n\nChecking current state...";

            // Read current camera permission
            const string webcamPath = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam";
            
            using var webcamKey = Registry.CurrentUser.OpenSubKey(webcamPath);
            var currentValue = webcamKey?.GetValue("Value")?.ToString() ?? "Not set";

            var sb = new StringBuilder();
            sb.AppendLine("Privacy Switch Test:");
            sb.AppendLine($"  Registry: HKCU\\{webcamPath}");
            sb.AppendLine($"  Current Value: {currentValue}");
            sb.AppendLine();
            sb.AppendLine("States:");
            sb.AppendLine("  'Allow' = Camera enabled for all apps");
            sb.AppendLine("  'Deny' = Camera blocked for all apps");
            sb.AppendLine();
            sb.AppendLine("To test manually:");
            sb.AppendLine("1. Try opening Windows Camera (should work if 'Allow')");
            sb.AppendLine("2. Change to 'Deny' in Windows Settings > Privacy > Camera");
            sb.AppendLine("3. Try opening Windows Camera again (should fail)");
            sb.AppendLine("4. This page can still read capabilities in SharedReadOnly mode");

            Status = "Privacy switch state read. See capabilities output.";
            Capabilities = sb.ToString();
        }
        catch (Exception ex)
        {
            Status = $"Error testing privacy switch: {ex.Message}";
        }

        await Task.CompletedTask;
    }

    public async Task ExportResultsAsync()
    {
        try
        {
            var spikeDoc = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "..", "docs", "camera-spike.md");
            spikeDoc = Path.GetFullPath(spikeDoc);

            if (!File.Exists(spikeDoc))
            {
                Status = $"Could not find {spikeDoc}";
                return;
            }

            var content = await File.ReadAllTextAsync(spikeDoc);
            
            // Update test setup section
            var sb = new StringBuilder();
            sb.AppendLine();
            sb.AppendLine("## Updated Test Results");
            sb.AppendLine();
            sb.AppendLine($"**Test Date:** {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"**Cameras Tested:** {_testResults.Count}");
            sb.AppendLine();

            foreach (var result in _testResults)
            {
                sb.AppendLine($"### {result.CameraName}");
                sb.AppendLine();
                sb.AppendLine($"- Device Path: `{result.DevicePath}`");
                sb.AppendLine($"- Tested: {result.Timestamp:yyyy-MM-dd HH:mm:ss}");
                sb.AppendLine();

                sb.AppendLine("| Property | Supported | Range | Auto | Notes |");
                sb.AppendLine("|----------|-----------|-------|------|-------|");
                
                AppendCapabilityRow(sb, "Brightness", result.Capabilities.Brightness);
                AppendCapabilityRow(sb, "Contrast", result.Capabilities.Contrast);
                AppendCapabilityRow(sb, "Saturation", result.Capabilities.Saturation);
                AppendCapabilityRow(sb, "Hue", result.Capabilities.Hue);
                AppendCapabilityRow(sb, "Sharpness", result.Capabilities.Sharpness);
                AppendCapabilityRow(sb, "Gamma", result.Capabilities.Gamma);
                AppendCapabilityRow(sb, "Gain", result.Capabilities.Gain);
                AppendCapabilityRow(sb, "Backlight Comp", result.Capabilities.BacklightCompensation);
                AppendCapabilityRow(sb, "White Balance", result.Capabilities.WhiteBalance);
                AppendCapabilityRow(sb, "Exposure", result.Capabilities.Exposure);
                AppendCapabilityRow(sb, "Focus", result.Capabilities.Focus);
                AppendCapabilityRow(sb, "Zoom", result.Capabilities.Zoom);
                AppendCapabilityRow(sb, "Pan", result.Capabilities.Pan);
                AppendCapabilityRow(sb, "Tilt", result.Capabilities.Tilt);
                AppendCapabilityRow(sb, "Roll", result.Capabilities.Roll);

                sb.AppendLine();
            }

            await File.AppendAllTextAsync(spikeDoc, sb.ToString());
            Status = $"✓ Results exported to {spikeDoc}";
        }
        catch (Exception ex)
        {
            Status = $"Error exporting: {ex.Message}";
        }
    }

    private void AppendCapabilityRow(StringBuilder sb, string name, ControlCapability cap)
    {
        var supported = cap.Supported ? "✓" : "✗";
        var range = cap.Supported && cap.Step > 0 ? $"{cap.Min:F0}..{cap.Max:F0}" : "-";
        var auto = cap.SupportsAuto ? "✓" : "-";
        var notes = cap.SupportedModes.Any() ? string.Join(", ", cap.SupportedModes) : "-";
        
        sb.AppendLine($"| {name} | {supported} | {range} | {auto} | {notes} |");
    }

    private class TestResult
    {
        public string CameraName { get; set; } = "";
        public string DevicePath { get; set; } = "";
        public CameraCapabilities Capabilities { get; set; } = new();
        public DateTime Timestamp { get; set; }
    }
}
