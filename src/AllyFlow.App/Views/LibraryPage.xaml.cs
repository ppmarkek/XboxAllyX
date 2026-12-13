using AllyFlow.App.Services;
using AllyFlow.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Windows.Storage.Pickers;

namespace AllyFlow.App.Views;

public sealed partial class LibraryPage : Page, IBackHandler
{
    public LibraryPage()
    {
        InitializeComponent();
    }

    public LibraryViewModel ViewModel => AppServices.Library;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel.Refresh();
    }

    public bool HandleBack()
    {
        if (!ViewModel.IsAddPanelOpen) return false;
        ViewModel.IsAddPanelOpen = false;
        AddRunningButton.Focus(FocusState.Keyboard);
        return true;
    }

    private void AddRunning_Click(object sender, RoutedEventArgs e) => ViewModel.OpenAddPanel();
    private void RefreshRunning_Click(object sender, RoutedEventArgs e) => ViewModel.RefreshRunning();

    private void CloseAdd_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.IsAddPanelOpen = false;
        AddRunningButton.Focus(FocusState.Keyboard);
    }

    private void Game_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is GameEntry g) ViewModel.Select(g);
    }

    private void Running_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is RunningWindowProcess p) ViewModel.AddFromProcess(p);
    }

    private void AddManual_Click(object sender, RoutedEventArgs e) => ViewModel.AddManual();

    private void OpenCard_Click(object sender, RoutedEventArgs e) => AppServices.State.RequestNavigate("card");
    private void Compare_Click(object sender, RoutedEventArgs e) => AppServices.State.RequestNavigate("compare");

    private async void PickExe_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.ComputerFolder };
            picker.FileTypeFilter.Add(".exe");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;
            ViewModel.ManualKey = file.Path;
            if (string.IsNullOrWhiteSpace(ViewModel.ManualName)) ViewModel.ManualName = Path.GetFileNameWithoutExtension(file.Path);
        }
        catch (Exception ex)
        {
            ViewModel.Status = "Не удалось открыть выбор файла: " + ex.Message;
        }
    }
}
