using AllyFlow.App.Controls;
using AllyFlow.App.Input;
using AllyFlow.App.Services;
using AllyFlow.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AllyFlow.App.Views;

public sealed partial class SettingsPage : Page, IConsolePage
{
    private static readonly IReadOnlyList<ButtonHint> s_comboHints = new ButtonHint[]
    {
        new("A", "Выбрать"), new("B", "Назад"), new("Y", "Сохранить"),
    };

    private static readonly IReadOnlyList<ButtonHint> s_plainHints = new ButtonHint[]
    {
        new("A", "Выбрать"), new("B", "Назад"),
    };

    /// <summary>Remembered for the page's lifetime in the process, so B from another tab returns to the same section.</summary>
    private static int s_section;

    public SettingsPage()
    {
        InitializeComponent();
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        Unloaded += (_, _) => ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        SectionRow(s_section).IsChecked = true;
        ShowSection(s_section);
    }

    public SettingsViewModel ViewModel => AppServices.SettingsPage;

    public static Brush CheckBrush(bool isWarning) => isWarning
        ? ThemeLookup.Brush("AfStateUnconfirmedBrush", 0xFFF2C14E)
        : ThemeLookup.Brush("AfTextSecondaryBrush", 0xFFA9B0BD);

    // ---------------- IConsolePage ----------------

    public IReadOnlyList<ButtonHint> Hints => s_section <= 1 ? s_comboHints : s_plainHints;
    public string StatusText => ViewModel.Status;
    public event EventHandler? HintsChanged;

    public bool HandleAction(GamepadAction action)
    {
        switch (action)
        {
            case GamepadAction.Y when s_section <= 1:
                ViewModel.Save();
                return true;
            // B inside the details goes back to the section list first.
            case GamepadAction.Back when ConsoleHints.IsWithin(ConsoleHints.Focused(this), DetailsScroller):
                return ConsoleHints.FocusKeyboard(SectionRow(s_section));
            // Right from the section list enters the details at their first control, not the nearest one.
            case GamepadAction.Right when ConsoleHints.IsWithin(ConsoleHints.Focused(this), SectionList):
                return Microsoft.UI.Xaml.Input.FocusManager.FindFirstFocusableElement(VisiblePanel()) is Control c
                       && ConsoleHints.FocusKeyboard(c);
        }
        return false;
    }

    public bool FocusDefault() => ConsoleHints.FocusKeyboard(SectionRow(s_section));

    // ---------------- Sections ----------------

    private RadioButton SectionRow(int i) => i switch
    {
        1 => SecKeyboard,
        2 => SecConflicts,
        3 => SecInterface,
        4 => SecRights,
        _ => SecGamepad,
    };

    private StackPanel VisiblePanel() => s_section switch
    {
        1 => PanelKeyboard,
        2 => PanelConflicts,
        3 => PanelInterface,
        4 => PanelRights,
        _ => PanelGamepad,
    };

    private void Section_GotFocus(object sender, RoutedEventArgs e)
    {
        // Selection follows controller focus; a tap selects through Checked as usual.
        if (sender is RadioButton { FocusState: not FocusState.Pointer } rb) rb.IsChecked = true;
    }

    private void Section_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string tag } || !int.TryParse(tag, out int i)) return;
        if (PanelGamepad is null) return; // during InitializeComponent
        ShowSection(i);
    }

    private void ShowSection(int i)
    {
        bool changed = s_section != i;
        s_section = i;
        PanelGamepad.Visibility = i == 0 ? Visibility.Visible : Visibility.Collapsed;
        PanelKeyboard.Visibility = i == 1 ? Visibility.Visible : Visibility.Collapsed;
        PanelConflicts.Visibility = i == 2 ? Visibility.Visible : Visibility.Collapsed;
        PanelInterface.Visibility = i == 3 ? Visibility.Visible : Visibility.Collapsed;
        PanelRights.Visibility = i == 4 ? Visibility.Visible : Visibility.Collapsed;
        DetailsScroller.ChangeView(null, 0, null, disableAnimation: true);
        if (changed) HintsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ViewModel_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsViewModel.Status)) HintsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Save_Click(object sender, RoutedEventArgs e) => ViewModel.Save();
    private void RestartElevated_Click(object sender, RoutedEventArgs e) => ViewModel.RestartElevated();
}
