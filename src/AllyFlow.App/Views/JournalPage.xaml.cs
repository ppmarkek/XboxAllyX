using AllyFlow.App.Services;
using AllyFlow.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace AllyFlow.App.Views;

public sealed partial class JournalPage : Page
{
    public JournalPage()
    {
        InitializeComponent();
    }

    public JournalViewModel ViewModel => AppServices.JournalPage;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel.RaiseSession();
    }

    private void Restore_Click(object sender, RoutedEventArgs e) => ViewModel.Restore();
    private void Emergency_Click(object sender, RoutedEventArgs e) => ViewModel.Emergency();
    private void Recover_Click(object sender, RoutedEventArgs e) => ViewModel.Recover();
}
