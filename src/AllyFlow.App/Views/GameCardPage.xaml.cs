using AllyFlow.App.Services;
using AllyFlow.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace AllyFlow.App.Views;

public sealed partial class GameCardPage : Page
{
    public GameCardPage()
    {
        InitializeComponent();
    }

    public GameCardViewModel ViewModel => AppServices.GameCard;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel.Refresh();
    }

    private void ToLibrary_Click(object sender, RoutedEventArgs e) => AppServices.State.RequestNavigate("library");
    private void Compare_Click(object sender, RoutedEventArgs e) => AppServices.State.RequestNavigate("compare");
    private void Refresh_Click(object sender, RoutedEventArgs e) => ViewModel.Refresh();
    private void Confirm_Click(object sender, RoutedEventArgs e) => ViewModel.ConfirmAfmfManually();
    private void FillDefaults_Click(object sender, RoutedEventArgs e) => ViewModel.FillDefaults();
}
