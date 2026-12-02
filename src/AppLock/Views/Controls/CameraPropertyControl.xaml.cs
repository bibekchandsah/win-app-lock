using System;
using AppLock.ViewModels.Camera;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace AppLock.Views.Controls;

/// <summary>
/// One camera property row: label, slider, numeric box and Auto toggle.
/// The row's data context is a <see cref="CameraPropertyViewModel"/>.
/// </summary>
public sealed partial class CameraPropertyControl : UserControl
{
    private bool _syncing;

    public CameraPropertyControl()
    {
        InitializeComponent();
    }

    private void NumberBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_syncing || DataContext is not CameraPropertyViewModel viewModel)
            return;

        if (double.IsNaN(args.NewValue))
        {
            // NumberBox reports NaN when the text is cleared; restore the last valid value.
            _syncing = true;
            try
            {
                sender.Value = viewModel.Value;
            }
            finally
            {
                _syncing = false;
            }
            return;
        }

        viewModel.Value = args.NewValue;
    }

    private void Slider_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (DataContext is CameraPropertyViewModel viewModel)
            viewModel.ResetToDefault();
    }
}
