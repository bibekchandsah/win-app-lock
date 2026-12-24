using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;

namespace AppLock.Services.Brightness;

public class BrightnessService : IDisposable
{
    private readonly Dictionary<string, IBrightnessProvider> _providers = new();
    private readonly Dictionary<string, SoftwareDimProvider> _softwareProviders = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _softwareLock = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private CancellationTokenSource? _debounceCts;
    private int _pendingBrightness = -1;
    private const int DebounceMilliseconds = 80;
    private readonly DispatcherQueue _dispatcher;
    private int _minSoftwareBrightness = 10;

    public event EventHandler<BrightnessChangedEventArgs>? BrightnessChanged;

    // Monitor enumeration
    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumDelegate lpfnEnum, IntPtr dwData);

    private delegate bool MonitorEnumDelegate(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    public BrightnessService(DispatcherQueue? dispatcher = null)
    {
        _dispatcher = dispatcher ?? DispatcherQueue.GetForCurrentThread();
        InitializeProviders();
    }

    private void InitializeProviders()
    {
        try
        {
            // Try WMI for built-in panel
            var wmiProvider = new WmiBrightnessProvider();
            if (wmiProvider.IsAvailable())
            {
                _providers[wmiProvider.DisplayId] = wmiProvider;
                System.Diagnostics.Debug.WriteLine("WMI brightness provider initialized");
            }

            // Try DDC/CI for external monitors
            var monitors = new List<IntPtr>();
            MonitorEnumDelegate monitorDelegate = (IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData) =>
            {
                monitors.Add(hMonitor);
                return true;
            };
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, monitorDelegate, IntPtr.Zero);

            int ddciCount = 0;
            foreach (var hMonitor in monitors)
            {
                try
                {
                    var displayId = $"DDC_{ddciCount}";
                    var ddciProvider = new DdcCiBrightnessProvider(hMonitor, displayId);
                    
                    // Test if it works (this is async but we'll do quick check)
                    if (ddciProvider.IsAvailable())
                    {
                        _providers[displayId] = ddciProvider;
                        ddciCount++;
                        System.Diagnostics.Debug.WriteLine($"DDC/CI provider initialized: {displayId}");
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Failed to initialize DDC/CI for monitor: {ex.Message}");
                }
            }

            System.Diagnostics.Debug.WriteLine($"Brightness service initialized with {_providers.Count} hardware providers");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to initialize brightness providers: {ex.Message}");
        }
    }

    /// <summary>True when at least one hardware provider (built-in panel or DDC/CI monitor) works.</summary>
    public bool IsAvailable => _providers.Count > 0;

    public void SetMinSoftwareBrightness(int percent)
    {
        if (percent < 0) percent = 0;
        if (percent > 50) percent = 50; // Max 50% floor
        _minSoftwareBrightness = percent;

        lock (_softwareLock)
        {
            foreach (var provider in _softwareProviders.Values)
            {
                provider.SetMinBrightness(percent);
            }
        }
    }

    /// <summary>Returns the hardware provider for one display, or null when it needs software dimming.</summary>
    private IBrightnessProvider? GetHardwareProviderFor(DisplayInfo display, List<DisplayInfo> displays)
    {
        if (display.IsBuiltIn)
        {
            return _providers.TryGetValue("WMI_BuiltIn", out var wmi) ? wmi : null;
        }

        // DDC/CI providers are keyed in monitor enumeration order; map them to the non-built-in displays in order.
        int index = 0;
        foreach (var d in displays)
        {
            if (d.IsBuiltIn) continue;
            if (ReferenceEquals(d, display))
            {
                return _providers.TryGetValue($"DDC_{index}", out var ddc) ? ddc : null;
            }
            index++;
        }

        return null;
    }

    private SoftwareDimProvider GetSoftwareProvider(string displayId)
    {
        lock (_softwareLock)
        {
            if (!_softwareProviders.TryGetValue(displayId, out var provider))
            {
                provider = new SoftwareDimProvider(displayId, _minSoftwareBrightness, _dispatcher);
                _softwareProviders[displayId] = provider;
            }
            return provider;
        }
    }

    public List<DisplayInfo> GetDisplays()
    {
        var displays = DisplayEnumerator.EnumerateDisplays();
        
        // Update control method based on available providers
        foreach (var display in displays)
        {
            var hardware = GetHardwareProviderFor(display, displays);
            if (hardware != null)
            {
                display.ControlMethod = hardware.ControlMethod;
            }
            else
            {
                display.ControlMethod = "Software dimming";
            }
        }

        return displays;
    }

    public async Task<int> GetBrightnessAsync(string? displayId = null)
    {
        try
        {
            // A specific software-dimmed display reports its own value.
            if (!string.IsNullOrEmpty(displayId) && displayId != "All")
            {
                var displays = DisplayEnumerator.EnumerateDisplays();
                var display = displays.FirstOrDefault(d => string.Equals(d.Id, displayId, StringComparison.OrdinalIgnoreCase));
                var hardware = display != null ? GetHardwareProviderFor(display, displays) : null;
                if (hardware != null) return await hardware.GetBrightnessAsync();
                return await GetSoftwareProvider(displayId).GetBrightnessAsync();
            }

            // If no display specified or all displays, use WMI if available
            if (string.IsNullOrEmpty(displayId) || displayId == "All")
            {
                if (_providers.TryGetValue("WMI_BuiltIn", out var provider))
                {
                    return await provider.GetBrightnessAsync();
                }
                
                // Try first DDC/CI provider
                var ddciProvider = _providers.FirstOrDefault(p => p.Value.ControlMethod.Contains("DDC/CI"));
                if (ddciProvider.Value != null)
                {
                    return await ddciProvider.Value.GetBrightnessAsync();
                }

                // No hardware control: report the software dimming value of the first display.
                var first = DisplayEnumerator.EnumerateDisplays().FirstOrDefault();
                if (first != null)
                {
                    return await GetSoftwareProvider(first.Id).GetBrightnessAsync();
                }
            }

            return 100;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"GetBrightness error: {ex.Message}");
            return 100;
        }
    }

    public async Task<bool> SetBrightnessAsync(int percent, string? displayId = null, bool debounce = true)
    {
        if (percent < 0) percent = 0;
        if (percent > 100) percent = 100;

        if (debounce)
        {
            // Debounce writes
            _pendingBrightness = percent;
            
            // Cancel any pending write
            _debounceCts?.Cancel();
            _debounceCts = new CancellationTokenSource();
            var token = _debounceCts.Token;

            try
            {
                await Task.Delay(DebounceMilliseconds, token);
                
                // Execute the write
                var finalPercent = _pendingBrightness;
                _pendingBrightness = -1;
                return await SetBrightnessImmediateAsync(finalPercent, displayId);
            }
            catch (TaskCanceledException)
            {
                // Debounce was cancelled, a newer value is coming
                return true;
            }
        }
        else
        {
            return await SetBrightnessImmediateAsync(percent, displayId);
        }
    }

    private async Task<bool> SetBrightnessImmediateAsync(int percent, string? displayId)
    {
        await _writeLock.WaitAsync();
        try
        {
            bool success = false;
            bool usedHardware = false;

            // If no display specified or all displays, try all hardware providers
            if (string.IsNullOrEmpty(displayId) || displayId == "All")
            {
                foreach (var provider in _providers.Values)
                {
                    try
                    {
                        if (await provider.SetBrightnessAsync(percent))
                        {
                            success = true;
                            usedHardware = true;
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"Provider {provider.DisplayId} failed: {ex.Message}");
                    }
                }

                // Software dimming for every display that has no hardware control.
                var displays = DisplayEnumerator.EnumerateDisplays();
                foreach (var display in displays)
                {
                    if (GetHardwareProviderFor(display, displays) != null) continue;
                    try
                    {
                        if (await GetSoftwareProvider(display.Id).SetBrightnessAsync(percent))
                        {
                            success = true;
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"Software dim {display.Id} failed: {ex.Message}");
                    }
                }
            }
            else
            {
                // One specific display: use its hardware provider, or software dimming when it has none.
                var displays = DisplayEnumerator.EnumerateDisplays();
                var display = displays.FirstOrDefault(d => string.Equals(d.Id, displayId, StringComparison.OrdinalIgnoreCase));
                var hardware = display != null ? GetHardwareProviderFor(display, displays) : null;

                if (display == null)
                {
                    // The chosen display is not connected: do not dim another display by mistake.
                    System.Diagnostics.Debug.WriteLine($"Brightness: display {displayId} not found");
                }
                else if (hardware != null)
                {
                    try { success = await hardware.SetBrightnessAsync(percent); }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Provider {hardware.DisplayId} failed: {ex.Message}"); }
                }
                else
                {
                    try { success = await GetSoftwareProvider(displayId).SetBrightnessAsync(percent); }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Software dim {displayId} failed: {ex.Message}"); }
                }
            }

            if (success)
            {
                BrightnessChanged?.Invoke(this, new BrightnessChangedEventArgs 
                { 
                    Brightness = percent,
                    DisplayId = displayId ?? "All"
                });
            }

            return success;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public void Dispose()
    {
        _debounceCts?.Cancel();
        _debounceCts?.Dispose();
        _writeLock?.Dispose();

        foreach (var provider in _providers.Values)
        {
            if (provider is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
        _providers.Clear();

        lock (_softwareLock)
        {
            foreach (var provider in _softwareProviders.Values)
            {
                try { provider.Dispose(); } catch { }
            }
            _softwareProviders.Clear();
        }
    }
}

public class BrightnessChangedEventArgs : EventArgs
{
    public int Brightness { get; set; }
    public string DisplayId { get; set; } = string.Empty;
}
