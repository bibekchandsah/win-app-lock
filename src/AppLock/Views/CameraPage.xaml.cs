using AppLock.ViewModels.Camera;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AppLock.Views;

public sealed partial class CameraPage : Page
{
    public CameraPageViewModel ViewModel { get; }

    public CameraPage()
    {
        ViewModel = new CameraPageViewModel();
        InitializeComponent();
        Loaded += CameraPage_Loaded;
    }

    private async void CameraPage_Loaded(object sender, RoutedEventArgs e)
    {
        await ViewModel.LoadAsync();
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
}
