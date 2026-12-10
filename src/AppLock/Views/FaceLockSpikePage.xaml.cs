using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using AppLock.Services.FaceLock;
using System;
using System.Text;

namespace AppLock.Views;

public sealed partial class FaceLockSpikePage : Page
{
    private readonly FaceLockSpikeService _spikeService;
    private WindowsHelloAvailability? _helloAvailability;
    private WindowsHelloVerificationResult? _helloVerification;
    private FaceDetectorAvailability? _faceDetectorAvailability;

    public FaceLockSpikePage()
    {
        InitializeComponent();
        _spikeService = new FaceLockSpikeService();
    }

    private async void CheckHelloButton_Click(object sender, RoutedEventArgs e)
    {
        CheckHelloButton.IsEnabled = false;
        HelloStatusText.Text = "Checking Windows Hello availability...";
        HelloStatusText.Visibility = Visibility.Visible;

        try
        {
            _helloAvailability = await _spikeService.CheckWindowsHelloAvailabilityAsync();

            var sb = new StringBuilder();
            sb.AppendLine($"Status: {_helloAvailability.Status}");
            sb.AppendLine($"Available: {(_helloAvailability.IsAvailable ? "YES" : "NO")}");
            sb.AppendLine($"Description: {_helloAvailability.StatusDescription}");
            
            if (_helloAvailability.Error != null)
            {
                sb.AppendLine($"Error: {_helloAvailability.Error.Message}");
            }

            HelloStatusText.Text = sb.ToString();
            HelloStatusText.Foreground = _helloAvailability.IsAvailable 
                ? new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Green)
                : new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Orange);

            TestHelloButton.Visibility = _helloAvailability.IsAvailable 
                ? Visibility.Visible 
                : Visibility.Collapsed;

            UpdateSummary();
        }
        catch (Exception ex)
        {
            HelloStatusText.Text = $"Exception: {ex.Message}\n\n{ex.StackTrace}";
            HelloStatusText.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Red);
        }
        finally
        {
            CheckHelloButton.IsEnabled = true;
        }
    }

    private async void TestHelloButton_Click(object sender, RoutedEventArgs e)
    {
        TestHelloButton.IsEnabled = false;
        HelloTestResultText.Text = "Requesting Windows Hello verification... (look at your camera or touch sensor)";
        HelloTestResultText.Visibility = Visibility.Visible;

        try
        {
            _helloVerification = await _spikeService.TestWindowsHelloVerificationAsync("AppLock Face Lock Spike Test");

            var sb = new StringBuilder();
            sb.AppendLine($"Result: {_helloVerification.Result}");
            sb.AppendLine($"Success: {(_helloVerification.Success ? "YES" : "NO")}");
            sb.AppendLine($"Description: {_helloVerification.ResultDescription}");
            sb.AppendLine($"Time: {_helloVerification.ElapsedMs}ms");
            
            if (_helloVerification.Error != null)
            {
                sb.AppendLine($"Error: {_helloVerification.Error.Message}");
            }

            HelloTestResultText.Text = sb.ToString();
            HelloTestResultText.Foreground = _helloVerification.Success
                ? new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Green)
                : new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Orange);

            UpdateSummary();
        }
        catch (Exception ex)
        {
            HelloTestResultText.Text = $"Exception: {ex.Message}\n\n{ex.StackTrace}";
            HelloTestResultText.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Red);
        }
        finally
        {
            TestHelloButton.IsEnabled = true;
        }
    }

    private async void CheckFaceDetectorButton_Click(object sender, RoutedEventArgs e)
    {
        CheckFaceDetectorButton.IsEnabled = false;
        FaceDetectorStatusText.Text = "Checking FaceDetector support...";
        FaceDetectorStatusText.Visibility = Visibility.Visible;

        try
        {
            _faceDetectorAvailability = await _spikeService.CheckFaceDetectorAvailabilityAsync();

            var sb = new StringBuilder();
            sb.AppendLine($"Supported: {(_faceDetectorAvailability.IsSupported ? "YES" : "NO")}");
            sb.AppendLine($"Description: {_faceDetectorAvailability.StatusDescription}");
            
            if (_faceDetectorAvailability.IsSupported)
            {
                sb.AppendLine($"Min face size: {_faceDetectorAvailability.MinDetectableFaceSize.Width}x{_faceDetectorAvailability.MinDetectableFaceSize.Height}");
                sb.AppendLine($"Max face size: {_faceDetectorAvailability.MaxDetectableFaceSize.Width}x{_faceDetectorAvailability.MaxDetectableFaceSize.Height}");
            }
            
            if (_faceDetectorAvailability.Error != null)
            {
                sb.AppendLine($"Error: {_faceDetectorAvailability.Error.Message}");
            }

            FaceDetectorStatusText.Text = sb.ToString();
            FaceDetectorStatusText.Foreground = _faceDetectorAvailability.IsSupported
                ? new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Green)
                : new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Orange);

            UpdateSummary();
        }
        catch (Exception ex)
        {
            FaceDetectorStatusText.Text = $"Exception: {ex.Message}\n\n{ex.StackTrace}";
            FaceDetectorStatusText.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Red);
        }
        finally
        {
            CheckFaceDetectorButton.IsEnabled = true;
        }
    }

    private void UpdateSummary()
    {
        var sb = new StringBuilder();
        
        if (_helloAvailability != null)
        {
            sb.AppendLine($"✓ Windows Hello: {(_helloAvailability.IsAvailable ? "Available" : "Not available")}");
        }
        
        if (_helloVerification != null)
        {
            sb.AppendLine($"✓ Verification test: {(_helloVerification.Success ? "Passed" : "Failed")} ({_helloVerification.ElapsedMs}ms)");
        }
        
        if (_faceDetectorAvailability != null)
        {
            sb.AppendLine($"✓ FaceDetector: {(_faceDetectorAvailability.IsSupported ? "Supported" : "Not supported")}");
        }

        sb.AppendLine();
        sb.AppendLine("ONNX Model: Requires manual research and license verification");

        if (sb.Length > 0)
        {
            SummaryText.Text = sb.ToString();
            SummaryText.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White);
            GenerateReportButton.IsEnabled = _helloAvailability != null || _faceDetectorAvailability != null;
        }
    }

    private void GenerateReportButton_Click(object sender, RoutedEventArgs e)
    {
        var report = GenerateReport();
        
        // For now, just show in a dialog
        var dialog = new ContentDialog
        {
            Title = "Spike Report Generated",
            Content = new ScrollViewer
            {
                Content = new TextBlock
                {
                    Text = report,
                    TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap,
                    FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"),
                    IsTextSelectionEnabled = true
                },
                MaxHeight = 500
            },
            CloseButtonText = "Close",
            XamlRoot = this.XamlRoot
        };

        _ = dialog.ShowAsync();
    }

    private string GenerateReport()
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Face Lock Spike Report");
        sb.AppendLine();
        sb.AppendLine($"Generated: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"OS: {Environment.OSVersion}");
        sb.AppendLine($"Machine: {Environment.MachineName}");
        sb.AppendLine();
        
        sb.AppendLine("## 1. Windows Hello Path");
        sb.AppendLine();
        if (_helloAvailability != null)
        {
            sb.AppendLine($"**Status**: {_helloAvailability.Status}");
            sb.AppendLine($"**Available**: {(_helloAvailability.IsAvailable ? "YES" : "NO")}");
            sb.AppendLine($"**Description**: {_helloAvailability.StatusDescription}");
            sb.AppendLine();
            
            if (_helloVerification != null)
            {
                sb.AppendLine("**Verification Test**:");
                sb.AppendLine($"- Result: {_helloVerification.Result}");
                sb.AppendLine($"- Success: {(_helloVerification.Success ? "YES" : "NO")}");
                sb.AppendLine($"- Time: {_helloVerification.ElapsedMs}ms");
                sb.AppendLine();
            }
        }
        else
        {
            sb.AppendLine("Not tested");
            sb.AppendLine();
        }
        
        sb.AppendLine("## 2. Face Detector Path");
        sb.AppendLine();
        if (_faceDetectorAvailability != null)
        {
            sb.AppendLine($"**Supported**: {(_faceDetectorAvailability.IsSupported ? "YES" : "NO")}");
            sb.AppendLine($"**Description**: {_faceDetectorAvailability.StatusDescription}");
            if (_faceDetectorAvailability.IsSupported)
            {
                sb.AppendLine($"**Min face size**: {_faceDetectorAvailability.MinDetectableFaceSize.Width}x{_faceDetectorAvailability.MinDetectableFaceSize.Height}");
                sb.AppendLine($"**Max face size**: {_faceDetectorAvailability.MaxDetectableFaceSize.Width}x{_faceDetectorAvailability.MaxDetectableFaceSize.Height}");
            }
            sb.AppendLine();
        }
        else
        {
            sb.AppendLine("Not tested");
            sb.AppendLine();
        }
        
        sb.AppendLine("## 3. ONNX Model");
        sb.AppendLine();
        sb.AppendLine("**Status**: Requires manual research");
        sb.AppendLine("**Action items**:");
        sb.AppendLine("- Research ONNX Model Zoo for face recognition models");
        sb.AppendLine("- Evaluate MobileFaceNet or similar lightweight models (<5MB)");
        sb.AppendLine("- Verify license permits commercial use and distribution");
        sb.AppendLine("- Test inference speed with Windows ML");
        sb.AppendLine();
        
        sb.AppendLine("## 4. Recommendation");
        sb.AppendLine();
        
        if (_helloAvailability?.IsAvailable == true)
        {
            sb.AppendLine("**Windows Hello is available** on this system. This is the preferred, secure path.");
            sb.AppendLine();
        }
        
        if (_faceDetectorAvailability?.IsSupported == true)
        {
            sb.AppendLine("**FaceDetector is supported**. Basic Face Unlock is technically feasible.");
            sb.AppendLine();
            sb.AppendLine("**Security considerations**:");
            sb.AppendLine("- RGB webcam path is significantly weaker than Windows Hello");
            sb.AppendLine("- Vulnerable to photo/video replay attacks");
            sb.AppendLine("- Requires explicit user consent and clear UI warnings");
            sb.AppendLine("- Must be restricted from high-security operations");
            sb.AppendLine();
        }
        
        sb.AppendLine("**Next steps**: Complete ONNX model research and license verification before proceeding.");
        sb.AppendLine();
        
        return sb.ToString();
    }
}
