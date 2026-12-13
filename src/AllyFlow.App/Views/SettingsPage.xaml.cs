using AllyFlow.App.Services;
using AllyFlow.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AllyFlow.App.Views;

public sealed partial class SettingsPage : Page
{
    public SettingsPage()
    {
        InitializeComponent();
    }

    public SettingsViewModel ViewModel => AppServices.SettingsPage;

    private void Save_Click(object sender, RoutedEventArgs e) => ViewModel.Save();
    private void Emergency_Click(object sender, RoutedEventArgs e) => ViewModel.Emergency();
}
