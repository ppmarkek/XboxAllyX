using AllyFlow.App.Controls;
using AllyFlow.App.Input;
using AllyFlow.App.Services;
using AllyFlow.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace AllyFlow.App.Views;

public sealed partial class GameCardPage : Page, IConsolePage
{
    private static readonly IReadOnlyList<ButtonHint> s_gameHints = new ButtonHint[]
    {
        new("A", "Выбрать"), new("B", "Назад"), new("X", "Сравнить"), new("Y", "Проверить AFMF"),
    };

    private static readonly IReadOnlyList<ButtonHint> s_noGameHints = new ButtonHint[]
    {
        new("A", "К библиотеке"), new("B", "Назад"),
    };

    public GameCardPage()
    {
        InitializeComponent();
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        Unloaded += (_, _) => ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
    }

    public GameCardViewModel ViewModel => AppServices.GameCard;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel.Refresh();
    }

    public IReadOnlyList<ButtonHint> Hints => ViewModel.HasGame ? s_gameHints : s_noGameHints;
    public string StatusText => ViewModel.Status;
    public event EventHandler? HintsChanged;

    public bool HandleAction(GamepadAction action)
    {
        if (!ViewModel.HasGame) return false;
        switch (action)
        {
            case GamepadAction.X: AppServices.State.RequestNavigate("compare"); return true;
            case GamepadAction.Y:
                CheckButton.StartBringIntoView();
                _ = ViewModel.CheckGenerationAsync();
                return true;
        }
        return false;
    }

    public bool FocusDefault() =>
        ViewModel.HasGame
            ? ConsoleHints.FocusKeyboard(SwitchButton) || ConsoleHints.FocusKeyboard(CheckButton)
            : ConsoleHints.FocusKeyboard(ToLibraryButton);

    private void ViewModel_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(GameCardViewModel.Status) or nameof(GameCardViewModel.HasGame))
            HintsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ToLibrary_Click(object sender, RoutedEventArgs e) => AppServices.State.RequestNavigate("library");
    private void Compare_Click(object sender, RoutedEventArgs e) => AppServices.State.RequestNavigate("compare");
    private void Switch_Click(object sender, RoutedEventArgs e) => ViewModel.ToggleAfmf();
    private void LowFps_Click(object sender, RoutedEventArgs e) => ViewModel.ToggleLowFps();
    private void Elevate_Click(object sender, RoutedEventArgs e) => ViewModel.RestartElevated();
    private async void Check_Click(object sender, RoutedEventArgs e) => await ViewModel.CheckGenerationAsync();

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.Refresh();
        ViewModel.Status = $"Статус AFMF прочитан из драйвера в {DateTime.Now:HH:mm:ss}: {ViewModel.DriverHeadline}.";
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => ViewModel.ConfirmAfmfManually();
    private void FillDefaults_Click(object sender, RoutedEventArgs e) => ViewModel.FillDefaults();
}
