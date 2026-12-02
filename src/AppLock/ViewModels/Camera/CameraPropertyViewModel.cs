using System;
using AppLock.Camera;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;

namespace AppLock.ViewModels.Camera;

/// <summary>
/// One row in the Camera page: a single camera property with its range, value and auto state.
/// The page's view model owns applying values; this object only reports user changes.
/// </summary>
public partial class CameraPropertyViewModel : ObservableObject
{
    private readonly Action<CameraPropertyViewModel> _onUserChanged;
    private bool _suppressChangeEvents;
    private double _defaultValue;

    public CameraPropertyViewModel(CameraProperty property, Action<CameraPropertyViewModel> onUserChanged)
    {
        Property = property;
        Label = CapabilityMatrix.DisplayName(property);
        _onUserChanged = onUserChanged;
    }

    public CameraProperty Property { get; }

    public string Label { get; }

    [ObservableProperty]
    private double _minimum;

    [ObservableProperty]
    private double _maximum;

    [ObservableProperty]
    private double _step = 1;

    [ObservableProperty]
    private double _value;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutoVisibility))]
    private bool _supportsAuto;

    [ObservableProperty]
    private bool _isAuto;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsableVisibility))]
    [NotifyPropertyChangedFor(nameof(RowOpacity))]
    private bool _isUsable;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WarningVisibility))]
    private string? _warning;

    [ObservableProperty]
    private string _details = "Not supported by this camera";

    public double RowOpacity => IsUsable ? 1.0 : 0.55;

    public Visibility AutoVisibility => SupportsAuto ? Visibility.Visible : Visibility.Collapsed;

    public Visibility UsableVisibility => IsUsable ? Visibility.Visible : Visibility.Collapsed;

    public Visibility WarningVisibility => string.IsNullOrWhiteSpace(Warning) ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Fills the row from a capability. A null capability means the camera lacks it.</summary>
    public void Load(CameraPropertyCapability? capability)
    {
        _suppressChangeEvents = true;
        try
        {
            if (capability is not { Supported: true })
            {
                IsUsable = false;
                SupportsAuto = false;
                IsAuto = false;
                Value = 0;
                Minimum = 0;
                Maximum = 1;
                Step = 1;
                _defaultValue = 0;
                Details = "Not supported by this camera";
                Warning = null;
                return;
            }

            Minimum = capability.Min;
            Maximum = capability.Max;
            Step = capability.Step > 0 ? capability.Step : 1;
            _defaultValue = capability.Default;
            Value = capability.Current;
            SupportsAuto = capability.SupportsAuto;
            IsAuto = capability.IsAuto;
            IsUsable = capability.CanSet;
            Warning = null;

            var range = $"Default {capability.Default}  •  {capability.Min} to {capability.Max}";
            Details = capability.CanSet
                ? range
                : $"Read-only on this camera  •  {range}";
        }
        finally
        {
            _suppressChangeEvents = false;
        }

        OnPropertyChanged(nameof(AutoVisibility));
        OnPropertyChanged(nameof(UsableVisibility));
        OnPropertyChanged(nameof(RowOpacity));
        OnPropertyChanged(nameof(WarningVisibility));
    }

    public void ResetToDefault()
    {
        if (!IsUsable)
            return;

        _suppressChangeEvents = true;
        try
        {
            Value = _defaultValue;
            IsAuto = false;
            Warning = null;
        }
        finally
        {
            _suppressChangeEvents = false;
        }

        _onUserChanged(this);
    }

    public void MarkApplied() => Warning = null;

    public void MarkFailed(string reason) => Warning = reason;

    partial void OnValueChanged(double value)
    {
        if (!_suppressChangeEvents)
            _onUserChanged(this);
    }

    partial void OnIsAutoChanged(bool value)
    {
        if (!_suppressChangeEvents)
            _onUserChanged(this);
    }
}
