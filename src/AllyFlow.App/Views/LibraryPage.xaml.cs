using AllyFlow.App.Controls;
using AllyFlow.App.Input;
using AllyFlow.App.Services;
using AllyFlow.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Windows.Storage.Pickers;

namespace AllyFlow.App.Views;

public sealed partial class LibraryPage : Page, IConsolePage
{
    private IReadOnlyList<ButtonHint> _hints = Array.Empty<ButtonHint>();

    public LibraryPage()
    {
        InitializeComponent();
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        Unloaded += (_, _) => ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        UpdateHints();
    }

    public LibraryViewModel ViewModel => AppServices.Library;

    public Visibility NotVisible(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel.Refresh();
    }

    // ---------------- IConsolePage ----------------

    public IReadOnlyList<ButtonHint> Hints => _hints;
    public string StatusText => ViewModel.Status;
    public event EventHandler? HintsChanged;

    public bool HandleAction(GamepadAction action)
    {
        if (ViewModel.IsAddPanelOpen)
        {
            switch (action)
            {
                case GamepadAction.Back: CloseAdd(); return true;
                case GamepadAction.X: ViewModel.RefreshRunning(); return true;
                case GamepadAction.Y: ConsoleHints.FocusKeyboard(ManualNameBox); return true;
            }
            return false;
        }

        switch (action)
        {
            case GamepadAction.Y:
                OpenAdd();
                return true;
            case GamepadAction.X when FocusedTile()?.Game is { } game:
                ViewModel.Select(game);
                AppServices.State.RequestNavigate("compare");
                return true;
        }
        return false;
    }

    public bool FocusDefault()
    {
        if (ViewModel.IsAddPanelOpen) return FocusAddDefault();
        // Back from the card: return to the tile of the game that was opened.
        int index = 0;
        if (AppServices.State.SelectedGame is { } g)
        {
            int i = IndexOf(g);
            if (i > 0) index = i;
        }
        return FocusTileAt(index);
    }

    private void UpdateHints()
    {
        List<ButtonHint> h;
        if (ViewModel.IsAddPanelOpen)
        {
            bool onRow = ConsoleHints.IsWithin(ConsoleHints.Focused(this), RunningRepeater);
            h = new()
            {
                new("A", onRow ? "Добавить" : "Выбрать"),
                new("B", "Закрыть"),
                new("X", "Обновить список"),
                new("Y", "Ввести вручную"),
            };
        }
        else
        {
            var tile = FocusedTile();
            h = new() { new("A", tile is { IsAdd: true } ? "Добавить" : "Открыть") };
            if (tile?.Game is not null) h.Add(new("X", "Сравнить"));
            h.Add(new("Y", "Добавить игру"));
        }

        bool changed = !ConsoleHints.Same(h, _hints);
        _hints = h;
        if (changed) HintsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Page_GotFocus(object sender, RoutedEventArgs e) => UpdateHints();

    private void ViewModel_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LibraryViewModel.Status)) HintsChanged?.Invoke(this, EventArgs.Empty);
        else if (e.PropertyName == nameof(LibraryViewModel.IsAddPanelOpen)) UpdateHints();
    }

    // ---------------- Tiles ----------------

    private LibraryTile? FocusedTile()
    {
        for (var d = ConsoleHints.Focused(this); d is not null; d = VisualTreeHelper.GetParent(d))
            if (d is GameTile t)
            {
                int i = TilesRepeater.GetElementIndex(t);
                return i >= 0 && i < ViewModel.Tiles.Count ? ViewModel.Tiles[i] : t.DataContext as LibraryTile;
            }
        return null;
    }

    private int IndexOf(GameEntry g)
    {
        for (int i = 0; i < ViewModel.Tiles.Count; i++)
            if (ReferenceEquals(ViewModel.Tiles[i].Game, g)) return i;
        return -1;
    }

    private bool FocusTileAt(int index)
    {
        if (index < 0 || index >= ViewModel.Tiles.Count) return false;
        if (TilesRepeater.GetOrCreateElement(index) is not GameTile tile) return false;
        tile.UpdateLayout();
        bool ok = tile.FocusTile(FocusState.Keyboard);
        if (ok) tile.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0.4 });
        return ok;
    }

    private void Tile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not GameTile t) return;
        int i = TilesRepeater.GetElementIndex(t);
        var tile = i >= 0 && i < ViewModel.Tiles.Count ? ViewModel.Tiles[i] : t.DataContext as LibraryTile;
        if (tile is null) return;
        if (tile.Game is null) { OpenAdd(); return; }
        ViewModel.Select(tile.Game);
        AppServices.State.RequestNavigate("card");
    }

    // ---------------- Add state ----------------

    private void OpenAdd_Click(object sender, RoutedEventArgs e) => OpenAdd();
    private void CloseAdd_Click(object sender, RoutedEventArgs e) => CloseAdd();
    private void Refresh_Click(object sender, RoutedEventArgs e) => ViewModel.RefreshRunning();

    private void OpenAdd()
    {
        ViewModel.OpenAddPanel();
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => FocusAddDefault());
    }

    private bool FocusAddDefault()
    {
        if (ViewModel.Running.Count > 0 && RunningRepeater.GetOrCreateElement(0) is Button first)
        {
            first.UpdateLayout();
            if (ConsoleHints.FocusKeyboard(first)) return true;
        }
        return ConsoleHints.FocusKeyboard(ManualNameBox);
    }

    private void CloseAdd()
    {
        ViewModel.IsAddPanelOpen = false;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => FocusTileAt(0));
    }

    private void AfterAdded(GameEntry entry)
    {
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => FocusTileAt(IndexOf(entry)));
    }

    private void Running_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is RunningWindowProcess p) AfterAdded(ViewModel.AddFromProcess(p));
    }

    private void AddManual_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.AddManual() is { } entry) AfterAdded(entry);
    }

    private async void PickExe_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (App.MainWindow is not { } window) return;
            // Windows App SDK picker: unlike Windows.Storage.Pickers it also works while Ally Flow runs as administrator.
            var picker = new FileOpenPicker(window.AppWindow.Id) { SuggestedStartLocation = PickerLocationId.ComputerFolder };
            picker.FileTypeFilter.Add(".exe");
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
