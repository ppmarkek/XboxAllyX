using System.Collections.ObjectModel;
using System.ComponentModel;
using AllyFlow.App.Services;
using AllyFlow.Core.Contracts;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AllyFlow.App.ViewModels;

public sealed class LibraryViewModel : ObservableObject
{
    private bool _isAddPanelOpen;
    private string _manualName = "";
    private string _manualKey = "";
    private string _status = "";
    private GameEntry? _watched;

    public LibraryViewModel()
    {
        State.PropertyChanged += OnStateChanged;
        State.Games.CollectionChanged += (_, _) => OnPropertyChanged(nameof(IsLibraryEmpty));
        Watch(State.SelectedGame);
    }

    public AppState State => AppServices.State;
    public ObservableCollection<RunningWindowProcess> Running { get; } = new();

    public bool IsLibraryEmpty => State.Games.Count == 0;
    public GameEntry? Selected => State.SelectedGame;
    public string SelectedName => Selected?.DisplayName ?? "";
    public string SelectedKeyText => Selected is null ? "" : $"{Selected.KeyKindText}: {Selected.Key}";
    public string PowerNowText => $"Сейчас питание: {Texts.Power(State.CurrentPower)}. Профиль применяется при запуске замера или игры.";

    public bool IsAddPanelOpen
    {
        get => _isAddPanelOpen;
        set
        {
            if (SetProperty(ref _isAddPanelOpen, value)) RaiseVisibility();
        }
    }

    public bool IsDetailsVisible => !IsAddPanelOpen && Selected is not null;
    public bool IsHintVisible => !IsAddPanelOpen && Selected is null;

    public string ManualName { get => _manualName; set => SetProperty(ref _manualName, value); }
    public string ManualKey { get => _manualKey; set => SetProperty(ref _manualKey, value); }
    public string Status { get => _status; set => SetProperty(ref _status, value); }

    // Radio-button bindings for the Battery / AC profile choosers.
    public bool? BatteryNone { get => Is(PowerSource.Battery, GenerationMode.None); set => SetMode(value, PowerSource.Battery, GenerationMode.None); }
    public bool? BatteryAfmf { get => Is(PowerSource.Battery, GenerationMode.Afmf); set => SetMode(value, PowerSource.Battery, GenerationMode.Afmf); }
    public bool? BatteryInGame { get => Is(PowerSource.Battery, GenerationMode.InGame); set => SetMode(value, PowerSource.Battery, GenerationMode.InGame); }
    public bool? AcNone { get => Is(PowerSource.AC, GenerationMode.None); set => SetMode(value, PowerSource.AC, GenerationMode.None); }
    public bool? AcAfmf { get => Is(PowerSource.AC, GenerationMode.Afmf); set => SetMode(value, PowerSource.AC, GenerationMode.Afmf); }
    public bool? AcInGame { get => Is(PowerSource.AC, GenerationMode.InGame); set => SetMode(value, PowerSource.AC, GenerationMode.InGame); }

    private bool? Is(PowerSource p, GenerationMode m) => Selected is not null && (Selected.For(p)?.Mode ?? GenerationMode.None) == m;

    private void SetMode(bool? value, PowerSource p, GenerationMode m)
    {
        if (value != true || Selected is null) return;
        var current = Selected.GetOrCreate(p);
        if (current.Mode == m) return;
        State.SaveProfile(Selected, current with { Mode = m });
        AppServices.Journal.Info($"{Selected.DisplayName}: профиль «{Texts.Power(p)}» — {Texts.Mode(m)}.");
        RaiseModes();
    }

    public void Refresh()
    {
        State.RefreshPower();
        OnPropertyChanged(nameof(PowerNowText));
        RaiseModes();
    }

    public void OpenAddPanel()
    {
        IsAddPanelOpen = true;
        RefreshRunning();
    }

    public void RefreshRunning()
    {
        Running.Clear();
        try
        {
            foreach (var p in WindowProcessEnumerator.GetVisibleWindowProcesses()) Running.Add(p);
            Status = Running.Count == 0
                ? "Окна запущенных программ не найдены. Запустите игру или добавьте её вручную."
                : $"Найдено окон: {Running.Count}. Выберите игру.";
        }
        catch (Exception ex)
        {
            Status = "Не удалось получить список окон: " + ex.Message;
        }
    }

    public void AddFromProcess(RunningWindowProcess p)
    {
        var entry = State.AddGame(p.ToGameId(), p.ProcessId);
        Select(entry);
        IsAddPanelOpen = false;
        Status = $"Добавлено: {entry.DisplayName}.";
    }

    public bool AddManual()
    {
        var key = ManualKey.Trim().Trim('"');
        var name = ManualName.Trim();
        if (key.Length == 0)
        {
            Status = "Укажите путь к exe, AUMID (например, Microsoft.Game_8wekyb3d8bbwe!Game) или имя процесса.";
            return false;
        }
        if (!Path.IsPathRooted(key) && !key.Contains('!') && !key.StartsWith(GameKeys.ProcessPrefix, StringComparison.Ordinal))
            key = GameKeys.ProcessPrefix + Path.GetFileNameWithoutExtension(key);
        if (name.Length == 0) name = Path.GetFileNameWithoutExtension(key.Replace(GameKeys.ProcessPrefix, ""));

        var entry = State.AddGame(new GameId(key, name), null);
        Select(entry);
        ManualKey = ManualName = "";
        IsAddPanelOpen = false;
        Status = $"Добавлено вручную: {entry.DisplayName}.";
        return true;
    }

    public void Select(GameEntry entry) => State.SelectedGame = entry;

    private void OnStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppState.SelectedGame))
        {
            Watch(State.SelectedGame);
            OnPropertyChanged(nameof(Selected));
            OnPropertyChanged(nameof(SelectedName));
            OnPropertyChanged(nameof(SelectedKeyText));
            RaiseVisibility();
            RaiseModes();
        }
        else if (e.PropertyName == nameof(AppState.CurrentPower))
        {
            OnPropertyChanged(nameof(PowerNowText));
        }
    }

    private void Watch(GameEntry? entry)
    {
        if (_watched is not null) _watched.PropertyChanged -= OnEntryChanged;
        _watched = entry;
        if (_watched is not null) _watched.PropertyChanged += OnEntryChanged;
    }

    private void OnEntryChanged(object? sender, PropertyChangedEventArgs e) => RaiseModes();

    private void RaiseVisibility()
    {
        OnPropertyChanged(nameof(IsDetailsVisible));
        OnPropertyChanged(nameof(IsHintVisible));
    }

    private void RaiseModes()
    {
        OnPropertyChanged(nameof(BatteryNone));
        OnPropertyChanged(nameof(BatteryAfmf));
        OnPropertyChanged(nameof(BatteryInGame));
        OnPropertyChanged(nameof(AcNone));
        OnPropertyChanged(nameof(AcAfmf));
        OnPropertyChanged(nameof(AcInGame));
    }
}
