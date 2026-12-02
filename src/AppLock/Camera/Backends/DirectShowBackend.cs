using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading.Tasks;

namespace AppLock.Camera.Backends;

/// <summary>
/// DirectShow property backend. Binds the camera's capture filter by device path and uses
/// <c>IAMVideoProcAmp</c> / <c>IAMCameraControl</c>, which work while another app is streaming.
/// All COM work runs on one dedicated STA thread.
/// </summary>
public sealed class DirectShowBackend : ICameraControlBackend
{
    private static readonly Guid ClsidSystemDeviceEnum = new("62BE5D10-60EB-11D0-BD3B-00A0C911CE86");
    private static readonly Guid ClsidVideoInputDeviceCategory = new("860BB310-5D01-11D0-BD3B-00A0C911CE86");
    private static readonly Guid IidBaseFilter = new("56A86895-0AD4-11CE-B03A-0020AF0BA770");

    private const int VideoProcAmpFlagAuto = 0x1;
    private const int VideoProcAmpFlagManual = 0x2;
    private const int CameraControlFlagAuto = 0x1;
    private const int CameraControlFlagManual = 0x2;

    private static readonly (CameraProperty Property, int Index)[] ProcAmpProperties =
    {
        (CameraProperty.Brightness, 0),
        (CameraProperty.Contrast, 1),
        (CameraProperty.Hue, 2),
        (CameraProperty.Saturation, 3),
        (CameraProperty.Sharpness, 4),
        (CameraProperty.Gamma, 5),
        (CameraProperty.WhiteBalance, 7),
        (CameraProperty.BacklightCompensation, 8),
        (CameraProperty.Gain, 9)
    };

    private static readonly (CameraProperty Property, int Index)[] CameraControlProperties =
    {
        (CameraProperty.Pan, 0),
        (CameraProperty.Tilt, 1),
        (CameraProperty.Roll, 2),
        (CameraProperty.Zoom, 3),
        (CameraProperty.Exposure, 4),
        (CameraProperty.Focus, 6)
    };

    private readonly StaWorker _worker = new("AppLock.Camera.DirectShow");
    private readonly Dictionary<string, object> _filters = new(StringComparer.OrdinalIgnoreCase);
    private string? _lastBindError;
    private bool _disposed;

    public string Name => "DirectShow";

    public Task<CameraCapabilitySet> GetCapabilitiesAsync(string deviceId)
        => _worker.InvokeAsync(() => GetCapabilitiesCore(deviceId));

    public Task<PropertyValue?> GetPropertyAsync(string deviceId, CameraProperty property)
        => _worker.InvokeAsync(() => GetPropertyCore(deviceId, property));

    public Task<bool> SetPropertyAsync(string deviceId, CameraProperty property, double value, bool auto)
        => _worker.InvokeAsync(() => SetPropertyCore(deviceId, property, value, auto));

    public void InvalidateCache(string? deviceId = null)
    {
        if (_disposed)
            return;

        try
        {
            _ = _worker.InvokeAsync(() =>
            {
                if (string.IsNullOrEmpty(deviceId))
                    ReleaseAllFilters();
                else
                    ReleaseCachedFilter(NormalizeKey(deviceId));
                return true;
            });
        }
        catch (ObjectDisposedException)
        {
            // Shutting down.
        }
    }

    private CameraCapabilitySet GetCapabilitiesCore(string deviceId)
    {
        var result = new CameraCapabilitySet
        {
            DeviceId = deviceId,
            Backend = Name
        };

        // Always rebind during discovery so hot-plugged or re-enabled devices get fresh ranges.
        ReleaseCachedFilter(NormalizeKey(deviceId));
        var filter = GetOrCreateFilter(deviceId);
        if (filter == null)
        {
            result.Error = "The camera could not be opened through DirectShow. It may be disabled, unplugged, or held exclusively by another app."
                           + (string.IsNullOrEmpty(_lastBindError) ? string.Empty : $" ({_lastBindError})");
            return result;
        }

        TryGetProcAmp(filter, out var procAmp);
        TryGetCameraControl(filter, out var cameraControl);

        foreach (var (property, index) in ProcAmpProperties)
        {
            var capability = ReadProcAmpCapability(procAmp, property, index);
            if (capability != null)
                result.Add(capability);
        }

        foreach (var (property, index) in CameraControlProperties)
        {
            var capability = ReadCameraControlCapability(cameraControl, property, index);
            if (capability != null)
                result.Add(capability);
        }

        return result;
    }

    private PropertyValue? GetPropertyCore(string deviceId, CameraProperty property)
    {
        var filter = GetOrCreateFilter(deviceId);
        if (filter == null)
            return null;

        if (TryGetProcAmpIndex(property, out var procIndex)
            && TryGetProcAmp(filter, out var procAmp)
            && procAmp is not null)
        {
            if (procAmp.Get(procIndex, out var value, out var flags) == 0)
                return new PropertyValue { Value = value, Auto = (flags & VideoProcAmpFlagAuto) != 0 };
            return null;
        }

        if (TryGetCameraIndex(property, out var cameraIndex)
            && TryGetCameraControl(filter, out var cameraControl)
            && cameraControl is not null)
        {
            if (cameraControl.Get(cameraIndex, out var value, out var flags) == 0)
                return new PropertyValue { Value = value, Auto = (flags & CameraControlFlagAuto) != 0 };
            return null;
        }

        return null;
    }

    private bool SetPropertyCore(string deviceId, CameraProperty property, double value, bool auto)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
            return false;

        var filter = GetOrCreateFilter(deviceId);
        if (filter == null)
            return false;

        int target = (int)Math.Round(value, MidpointRounding.AwayFromZero);

        if (TryGetProcAmpIndex(property, out var procIndex)
            && TryGetProcAmp(filter, out var procAmp)
            && procAmp is not null)
        {
            int flags = auto ? VideoProcAmpFlagAuto : VideoProcAmpFlagManual;
            try
            {
                if (procAmp.Set(procIndex, target, flags) != 0)
                    return false;

                return auto || VerifyReadBack(procAmp.GetRange, procAmp.Get, procIndex, target);
            }
            catch (Exception)
            {
                return false;
            }
        }

        if (TryGetCameraIndex(property, out var cameraIndex)
            && TryGetCameraControl(filter, out var cameraControl)
            && cameraControl is not null)
        {
            int flags = auto ? CameraControlFlagAuto : CameraControlFlagManual;
            try
            {
                if (cameraControl.Set(cameraIndex, target, flags) != 0)
                    return false;

                return auto || VerifyReadBack(cameraControl.GetRange, cameraControl.Get, cameraIndex, target);
            }
            catch (Exception)
            {
                return false;
            }
        }

        return false;
    }

    private static bool VerifyReadBack(
        RangeReader getRange,
        ValueReader getValue,
        int index,
        int target)
    {
        if (getValue(index, out var read, out _) != 0)
            return true; // The set succeeded but this driver will not read values back.

        int step = 1;
        if (getRange(index, out _, out _, out var reportedStep, out _, out _) == 0 && reportedStep > 0)
            step = reportedStep;

        return Math.Abs(read - target) <= step;
    }

    private CameraPropertyCapability? ReadProcAmpCapability(IAMVideoProcAmp? api, CameraProperty property, int index)
    {
        if (api == null)
            return null;

        try
        {
            if (api.GetRange(index, out var min, out var max, out var step, out var def, out var caps) != 0)
                return null;

            int current = def;
            int flags = 0;
            if (api.Get(index, out var value, out var currentFlags) == 0)
            {
                current = value;
                flags = currentFlags;
            }

            bool supportsAuto = (caps & VideoProcAmpFlagAuto) != 0;
            bool supportsManual = (caps & VideoProcAmpFlagManual) != 0 || caps == 0;

            return new CameraPropertyCapability
            {
                Property = property,
                Supported = true,
                CanSet = supportsAuto || supportsManual,
                Min = min,
                Max = max,
                Step = step <= 0 ? 1 : step,
                Default = def,
                Current = current,
                SupportsAuto = supportsAuto,
                IsAuto = supportsAuto && (flags & VideoProcAmpFlagAuto) != 0,
                Error = supportsAuto || supportsManual ? null : "Read-only on this camera"
            };
        }
        catch (Exception ex)
        {
            return new CameraPropertyCapability
            {
                Property = property,
                Supported = false,
                Error = ex.Message
            };
        }
    }

    private CameraPropertyCapability? ReadCameraControlCapability(IAMCameraControl? api, CameraProperty property, int index)
    {
        if (api == null)
            return null;

        try
        {
            if (api.GetRange(index, out var min, out var max, out var step, out var def, out var caps) != 0)
                return null;

            int current = def;
            int flags = 0;
            if (api.Get(index, out var value, out var currentFlags) == 0)
            {
                current = value;
                flags = currentFlags;
            }

            bool supportsAuto = (caps & CameraControlFlagAuto) != 0;
            bool supportsManual = (caps & CameraControlFlagManual) != 0 || caps == 0;

            return new CameraPropertyCapability
            {
                Property = property,
                Supported = true,
                CanSet = supportsAuto || supportsManual,
                Min = min,
                Max = max,
                Step = step <= 0 ? 1 : step,
                Default = def,
                Current = current,
                SupportsAuto = supportsAuto,
                IsAuto = supportsAuto && (flags & CameraControlFlagAuto) != 0,
                Error = supportsAuto || supportsManual ? null : "Read-only on this camera"
            };
        }
        catch (Exception ex)
        {
            return new CameraPropertyCapability
            {
                Property = property,
                Supported = false,
                Error = ex.Message
            };
        }
    }

    private object? GetOrCreateFilter(string deviceId)    {
        var key = NormalizeKey(deviceId);
        if (string.IsNullOrEmpty(key))
            return null;

        if (_filters.TryGetValue(key, out var cached))
            return cached;

        var filter = FindAndBindFilter(key);
        if (filter != null)
            _filters[key] = filter;
        return filter;
    }

    /// <summary>Lists DirectShow devices and the identity keys used to match WinRT ids.</summary>
    internal Task<List<(string Name, string Path, string Key)>> DiagnoseDevicesAsync()
        => _worker.InvokeAsync(() =>
        {
            var monikers = EnumerateMonikers();
            try
            {
                return monikers
                    .Select(m => (m.FriendlyName, m.DevicePath, m.Key))
                    .ToList();
            }
            finally
            {
                foreach (var entry in monikers)
                    ReleaseComObject(entry.Moniker);
            }
        });

    private object? FindAndBindFilter(string normalizedKey)
    {
        var monikers = EnumerateMonikers();
        object? filter = null;
        try
        {
            foreach (var entry in monikers)
            {
                if (!string.Equals(entry.Key, normalizedKey, StringComparison.OrdinalIgnoreCase))
                    continue;

                var iid = IidBaseFilter;
                try
                {
                    entry.Moniker.BindToObject(null!, null!, ref iid, out filter);
                    _lastBindError = null;
                }
                catch (Exception ex)
                {
                    filter = null;
                    _lastBindError = ex is COMException com
                        ? $"{ex.GetType().Name} 0x{com.HResult:X8}: {ex.Message}"
                        : $"{ex.GetType().Name}: {ex.Message}";
                }

                break;
            }
        }
        finally
        {
            foreach (var entry in monikers)
                ReleaseComObject(entry.Moniker);
        }

        return filter;
    }

    private static List<MonikerEntry> EnumerateMonikers()
    {
        var result = new List<MonikerEntry>();
        object? deviceEnumeratorObject = null;
        IEnumMoniker? enumerator = null;

        try
        {
            var enumType = Type.GetTypeFromCLSID(ClsidSystemDeviceEnum);
            if (enumType == null)
                return result;

            deviceEnumeratorObject = Activator.CreateInstance(enumType);
            if (deviceEnumeratorObject is not ICreateDevEnum deviceEnumerator)
                return result;

            var category = ClsidVideoInputDeviceCategory;
            if (deviceEnumerator.CreateClassEnumerator(ref category, out enumerator, 0) != 0 || enumerator == null)
                return result;

            while (enumerator.Next(1, out var moniker, IntPtr.Zero) == 0 && moniker != null)
            {
                string displayName = string.Empty;
                string friendlyName = string.Empty;
                string devicePath = string.Empty;

                try
                {
                    moniker.GetDisplayName(null!, null!, out displayName);
                }
                catch (Exception)
                {
                    // Some monikers have no display name; the properties below still work.
                }

                try
                {
                    var bag = (IPropertyBag)moniker;
                    if (bag.Read("FriendlyName", out var nameValue, IntPtr.Zero) == 0)
                        friendlyName = nameValue?.ToString() ?? string.Empty;
                    if (bag.Read("DevicePath", out var pathValue, IntPtr.Zero) == 0)
                        devicePath = pathValue?.ToString() ?? string.Empty;
                }
                catch (Exception)
                {
                    // IPropertyBag is optional; fall back to the display name.
                }

                if (string.IsNullOrWhiteSpace(devicePath))
                    devicePath = displayName;
                if (string.IsNullOrWhiteSpace(friendlyName))
                    friendlyName = displayName;

                result.Add(new MonikerEntry(moniker, friendlyName, devicePath, NormalizeKey(devicePath)));
            }
        }
        catch (Exception)
        {
            foreach (var entry in result)
                ReleaseComObject(entry.Moniker);
            result.Clear();
        }
        finally
        {
            if (enumerator != null)
                ReleaseComObject(enumerator);
            if (deviceEnumeratorObject != null)
                ReleaseComObject(deviceEnumeratorObject);
        }

        return result;
    }

    /// <summary>
    /// Reduces a WinRT device id or a DirectShow device path to the shared PnP instance part.
    /// The interface GUID differs between WinRT and DirectShow, so it is stripped.
    /// </summary>
    internal static string NormalizeKey(string? devicePath)
    {
        if (string.IsNullOrWhiteSpace(devicePath))
            return string.Empty;

        var value = devicePath.Trim();
        if (value.StartsWith("@device:pnp:", StringComparison.OrdinalIgnoreCase))
            value = value.Substring("@device:pnp:".Length);

        value = value.Replace('/', '\\').Replace('#', '\\');

        if (value.StartsWith(@"\\?\", StringComparison.Ordinal))
            value = value.Substring(4);

        // Strip the device interface GUID and anything after it.
        int guidIndex = value.IndexOf(@"\{", StringComparison.Ordinal);
        if (guidIndex > 0)
            value = value[..guidIndex];

        return value.Trim('\\').ToLowerInvariant();
    }

    private void ReleaseCachedFilter(string key)
    {
        if (string.IsNullOrEmpty(key))
            return;

        if (_filters.Remove(key, out var filter))
            ReleaseComObject(filter);
    }

    private void ReleaseAllFilters()
    {
        foreach (var filter in _filters.Values)
            ReleaseComObject(filter);
        _filters.Clear();
    }

    private static void ReleaseComObject(object? value)
    {
        if (value == null)
            return;

        try
        {
            if (Marshal.IsComObject(value))
                Marshal.ReleaseComObject(value);
        }
        catch (Exception)
        {
            // Releasing a COM object must never throw out of a hook/cleanup path.
        }
    }

    private static bool TryGetProcAmp(object filter, out IAMVideoProcAmp? api)
    {
        try
        {
            api = (IAMVideoProcAmp)filter;
            return true;
        }
        catch (Exception)
        {
            api = null;
            return false;
        }
    }

    private static bool TryGetCameraControl(object filter, out IAMCameraControl? api)
    {
        try
        {
            api = (IAMCameraControl)filter;
            return true;
        }
        catch (Exception)
        {
            api = null;
            return false;
        }
    }

    private static bool TryGetProcAmpIndex(CameraProperty property, out int index)
    {
        foreach (var (candidate, candidateIndex) in ProcAmpProperties)
        {
            if (candidate == property)
            {
                index = candidateIndex;
                return true;
            }
        }

        index = -1;
        return false;
    }

    private static bool TryGetCameraIndex(CameraProperty property, out int index)
    {
        foreach (var (candidate, candidateIndex) in CameraControlProperties)
        {
            if (candidate == property)
            {
                index = candidateIndex;
                return true;
            }
        }

        index = -1;
        return false;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        try
        {
            _worker.InvokeAsync(() =>
            {
                ReleaseAllFilters();
                return true;
            }).Wait(TimeSpan.FromSeconds(2));
        }
        catch (Exception)
        {
            // Nothing useful to do during shutdown.
        }

        _worker.Dispose();
    }

    private sealed record MonikerEntry(IMoniker Moniker, string FriendlyName, string DevicePath, string Key);

    private delegate int RangeReader(int property, out int min, out int max, out int step, out int defaultValue, out int capsFlags);

    private delegate int ValueReader(int property, out int value, out int flags);

    [ComImport]
    [Guid("29840822-5B84-11D0-BD3B-00A0C911CE86")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICreateDevEnum
    {
        [PreserveSig]
        int CreateClassEnumerator(ref Guid pType, out IEnumMoniker? ppEnumMoniker, int dwFlags);
    }

    [ComImport]
    [Guid("00000102-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumMoniker
    {
        [PreserveSig]
        int Next(uint celt, [MarshalAs(UnmanagedType.Interface)] out IMoniker? rgelt, IntPtr pceltFetched);

        [PreserveSig]
        int Skip(uint celt);

        [PreserveSig]
        int Reset();

        [PreserveSig]
        int Clone(out IEnumMoniker? ppenum);
    }

    [ComImport]
    [Guid("55272A00-42CB-11CE-8135-00AA004BB851")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyBag
    {
        [PreserveSig]
        int Read(
            [MarshalAs(UnmanagedType.LPWStr)] string pszPropName,
            [MarshalAs(UnmanagedType.Struct)] out object? pVar,
            IntPtr pErrorLog);

        [PreserveSig]
        int Write(
            [MarshalAs(UnmanagedType.LPWStr)] string pszPropName,
            [MarshalAs(UnmanagedType.Struct)] ref object pVar);
    }

    [ComImport]
    [Guid("C6E13360-30AC-11D0-A18C-00A0C9118956")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAMVideoProcAmp
    {
        [PreserveSig]
        int GetRange(
            int property,
            out int min,
            out int max,
            out int step,
            out int defaultValue,
            out int capsFlags);

        [PreserveSig]
        int Set(int property, int value, int flags);

        [PreserveSig]
        int Get(int property, out int value, out int flags);
    }

    [ComImport]
    [Guid("C6E13370-30AC-11D0-A18C-00A0C9118956")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAMCameraControl
    {
        [PreserveSig]
        int GetRange(
            int property,
            out int min,
            out int max,
            out int step,
            out int defaultValue,
            out int capsFlags);

        [PreserveSig]
        int Set(int property, int value, int flags);

        [PreserveSig]
        int Get(int property, out int value, out int flags);
    }
}
