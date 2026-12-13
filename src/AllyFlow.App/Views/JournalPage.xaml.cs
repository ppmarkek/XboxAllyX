using AllyFlow.App.Controls;
using AllyFlow.App.Input;
using AllyFlow.App.Services;
using AllyFlow.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;

namespace AllyFlow.App.Views;

public sealed partial class JournalPage : Page, IConsolePage
{
    private static readonly IReadOnlyList<ButtonHint> s_hints = new ButtonHint[]
    {
        new("A", "Выбрать"), new("B", "Назад"), new("X", "Проверить сессию"), new("Y", "Выключить AFMF"),
    };

    public JournalPage()
    {
        InitializeComponent();
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        Unloaded += (_, _) => ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
    }

    public JournalViewModel ViewModel => AppServices.JournalPage;

    /// <summary>Icon color per level; the glyph shape and the word carry the meaning too.</summary>
    public static Brush LevelBrush(string level) => level switch
    {
        "warn" => ThemeLookup.Brush("AfStateUnconfirmedBrush", 0xFFF2C14E),
        "error" => ThemeLookup.Brush("AfStateUnavailableBrush", 0xFFFF7A6B),
        _ => ThemeLookup.Brush("AfTextSecondaryBrush", 0xFFA9B0BD),
    };

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel.RaiseSession();
    }

    public IReadOnlyList<ButtonHint> Hints => s_hints;
    public string StatusText => ViewModel.Status;
    public event EventHandler? HintsChanged;

    public bool HandleAction(GamepadAction action)
    {
        switch (action)
        {
            case GamepadAction.X: ViewModel.Recover(); return true;
            case GamepadAction.Y: ViewModel.Emergency(); return true;
        }
        return false;
    }

    public bool FocusDefault() => ConsoleHints.FocusKeyboard(EmergencyButton);

    private void ViewModel_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(JournalViewModel.Status)) HintsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Restore_Click(object sender, RoutedEventArgs e) => ViewModel.Restore();
    private void Emergency_Click(object sender, RoutedEventArgs e) => ViewModel.Emergency();
    private void Recover_Click(object sender, RoutedEventArgs e) => ViewModel.Recover();
}
