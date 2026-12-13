using AllyFlow.App.Services;
using AllyFlow.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace AllyFlow.App.Views;

public sealed partial class ComparePage : Page, IBackHandler
{
    public ComparePage()
    {
        InitializeComponent();
    }

    public CompareViewModel ViewModel => AppServices.Compare;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel.OnShown();
    }

    /// <summary>B on this screen = revert to the settings that were active before the measurement.</summary>
    public bool HandleBack() => ViewModel.Revert();

    private async void Start_Click(object sender, RoutedEventArgs e) => await ViewModel.StartAsync();
    private void Revert_Click(object sender, RoutedEventArgs e) => ViewModel.Revert();
    private void Cancel_Click(object sender, RoutedEventArgs e) => ViewModel.Cancel();
    private void FindProcess_Click(object sender, RoutedEventArgs e) => ViewModel.FindProcess();
    private void SaveRating_Click(object sender, RoutedEventArgs e) => ViewModel.SaveRating();
    private void ToLibrary_Click(object sender, RoutedEventArgs e) => AppServices.State.RequestNavigate("library");

    private void RateRun_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is RunItem r) ViewModel.SelectForRating(r);
    }

    private void Winner_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is RunItem r) ViewModel.SaveWinner(r);
    }
}
