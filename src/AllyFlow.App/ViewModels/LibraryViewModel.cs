using System.Collections.ObjectModel;
using System.ComponentModel;
using AllyFlow.App.Services;
using AllyFlow.Core.Contracts;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AllyFlow.App.ViewModels;

/// <summary>One library tile: the «Добавить» tile first, then one per game.</summary>
public sealed class LibraryTile : ObservableObject
{
    private LibraryTile(GameEntry? game) => Game = game;

    public static LibraryTile Add() => new(null);

    public static LibraryTile For(GameEntry game)
    {
        var t = new LibraryTile(game);
        game.PropertyChanged += t.OnGameChanged;
        return t;
    }

    public GameEntry? Game { get; }
    public bool IsAdd => Game is null;
    public string Title => Game?.DisplayName ?? "Добавить игру";
    public string? HueKey => Game?.Key;

    /// <summary>Profile for the current power source, e.g. «Батарея: AFMF».</summary>
    public string? Subtitle => Game is null
        ? "Запущенную или вручную"
        : $"{Texts.Power(AppServices.State.CurrentPower)}: {LibraryViewModel.ShortMode(Game.For(AppServices.State.CurrentPower)?.Mode ?? GenerationMode.None)}";

    public void Detach()
    {
        if (Game is not null) Game.PropertyChanged -= OnGameChanged;
    }

    public void RaiseSubtitle() => OnPropertyChanged(nameof(Subtitle));

    private void OnGameChanged(object? sender, PropertyChangedEventArgs e) => RaiseSubtitle();
}

public sealed class LibraryViewModel : ObservableObject
{
    private bool _isAddPanelOpen;
    private string _manualName = "";
    private string _manualKey = "";
    private string _status = "";

    public LibraryViewModel()
    {
        State.PropertyChanged += OnStateChanged;
        State.Games.CollectionChanged += (_, _) => RebuildTiles();
        RebuildTiles();
    }

    public AppState State => AppServices.State;
    public ObservableCollection<RunningWindowProcess> Running { get; } = new();
    public ObservableCollection<LibraryTile> Tiles { get; } = new();

    public bool IsLibraryEmpty => State.Games.Count == 0;

    public string CountText => State.Games.Count switch
    {
        0 => "Игр пока нет",
        var n => $"{n} {Plural(n, "игра", "игры", "игр")}",
    };

    public bool IsAddPanelOpen
    {
        get => _isAddPanelOpen;
        set
        {
            if (SetProperty(ref _isAddPanelOpen, value)) OnPropertyChanged(nameof(IsGridVisible));
        }
    }

    public bool IsGridVisible => !IsAddPanelOpen;
    public bool HasRunning => Running.Count > 0;

    public string ManualName { get => _manualName; set => SetProperty(ref _manualName, value); }
    public string ManualKey { get => _manualKey; set => SetProperty(ref _manualKey, value); }
    public string Status { get => _status; set => SetProperty(ref _status, value); }

    public static string ShortMode(GenerationMode m) => m switch
    {
        GenerationMode.None => "без генерации",
        GenerationMode.Afmf => "AFMF",
        GenerationMode.InGame => "генерация в игре",
        _ => m.ToString(),
    };

    private static string Plural(int n, string one, string few, string many)
    {
        int n10 = n % 10, n100 = n % 100;
        if (n10 == 1 && n100 != 11) return one;
        if (n10 is >= 2 and <= 4 && n100 is < 12 or > 14) return few;
        return many;
    }

    public void Refresh()
    {
        State.RefreshPower();
        foreach (var t in Tiles) t.RaiseSubtitle();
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
        OnPropertyChanged(nameof(HasRunning));
    }

    public GameEntry AddFromProcess(RunningWindowProcess p)
    {
        var entry = State.AddGame(p.ToGameId(), p.ProcessId);
        Select(entry);
        IsAddPanelOpen = false;
        Status = $"Добавлено: {entry.DisplayName}.";
        return entry;
    }

    public GameEntry? AddManual()
    {
        var key = ManualKey.Trim().Trim('"');
        var name = ManualName.Trim();
        if (key.Length == 0)
        {
            Status = "Укажите путь к exe, AUMID (например, Microsoft.Game_8wekyb3d8bbwe!Game) или имя процесса.";
            return null;
        }
        if (!Path.IsPathRooted(key) && !key.Contains('!') && !key.StartsWith(GameKeys.ProcessPrefix, StringComparison.Ordinal))
            key = GameKeys.ProcessPrefix + Path.GetFileNameWithoutExtension(key);
        if (name.Length == 0) name = Path.GetFileNameWithoutExtension(key.Replace(GameKeys.ProcessPrefix, ""));

        var entry = State.AddGame(new GameId(key, name), null);
        Select(entry);
        ManualKey = ManualName = "";
        IsAddPanelOpen = false;
        Status = $"Добавлено вручную: {entry.DisplayName}.";
        return entry;
    }

    public void Select(GameEntry entry) => State.SelectedGame = entry;

    private void RebuildTiles()
    {
        foreach (var t in Tiles) t.Detach();
        Tiles.Clear();
        Tiles.Add(LibraryTile.Add());
        foreach (var g in State.Games) Tiles.Add(LibraryTile.For(g));
        OnPropertyChanged(nameof(IsLibraryEmpty));
        OnPropertyChanged(nameof(CountText));
    }

    private void OnStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppState.CurrentPower))
            foreach (var t in Tiles) t.RaiseSubtitle();
    }
}
