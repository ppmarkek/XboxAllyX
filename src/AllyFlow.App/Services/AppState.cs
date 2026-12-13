using System.Collections.ObjectModel;
using AllyFlow.App.Native;
using AllyFlow.Core.Contracts;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AllyFlow.App.Services;

/// <summary>A game in the library with its two power-source profiles.</summary>
public sealed class GameEntry : ObservableObject
{
    private GameProfile? _battery;
    private GameProfile? _ac;
    private int? _processId;

    public GameEntry(GameId id) => Id = id;

    public GameId Id { get; }
    public string DisplayName => Id.DisplayName;
    public string Key => Id.Key;
    public string KeyKindText => Texts.KeyKind(Id.Key);

    public GameProfile? Battery
    {
        get => _battery;
        set { if (SetProperty(ref _battery, value)) OnPropertyChanged(nameof(Summary)); }
    }

    public GameProfile? Ac
    {
        get => _ac;
        set { if (SetProperty(ref _ac, value)) OnPropertyChanged(nameof(Summary)); }
    }

    /// <summary>Last known PID of the running game, if it was seen running.</summary>
    public int? ProcessId { get => _processId; set => SetProperty(ref _processId, value); }

    public string Summary =>
        $"Батарея: {Texts.Mode(Battery?.Mode ?? GenerationMode.None)} · Сеть: {Texts.Mode(Ac?.Mode ?? GenerationMode.None)}";

    public GameProfile? For(PowerSource p) => p == PowerSource.Battery ? Battery : Ac;

    public GameProfile GetOrCreate(PowerSource p) => For(p) ?? ProfileDefaults.NewDefault(Id, p);

    public void Set(GameProfile p)
    {
        if (p.Power == PowerSource.Battery) Battery = p;
        else Ac = p;
    }
}

public sealed record ActiveSessionInfo(
    GameId Game,
    GenerationMode Mode,
    PowerSource Power,
    int ProcessId,
    DateTimeOffset StartedAt,
    SessionApplyResult ApplyResult);

/// <summary>Shared UI state: library, selected game, active session, power and window state.</summary>
public sealed class AppState : ObservableObject
{
    private readonly IProfileStore _store;
    private readonly JournalService _journal;
    private GameEntry? _selected;
    private ActiveSessionInfo? _active;
    private PowerSource _power = PowerSource.AC;
    private bool _isForeground = true;

    public AppState(IProfileStore store, JournalService journal)
    {
        _store = store;
        _journal = journal;
    }

    public ObservableCollection<GameEntry> Games { get; } = new();

    public GameEntry? SelectedGame { get => _selected; set => SetProperty(ref _selected, value); }

    /// <summary>The contract has no "current session" query, so the UI tracks what it applied.</summary>
    public ActiveSessionInfo? ActiveSession { get => _active; set => SetProperty(ref _active, value); }

    public PowerSource CurrentPower { get => _power; private set => SetProperty(ref _power, value); }

    /// <summary>False when the window is minimized or not in the foreground.</summary>
    public bool IsForeground { get => _isForeground; set => SetProperty(ref _isForeground, value); }

    /// <summary>Raised to switch the main tab (tags: library, card, compare, journal, settings).</summary>
    public event Action<string>? NavigateRequested;
    public event Action? MinimizeRequested;

    public void RequestNavigate(string tag) => NavigateRequested?.Invoke(tag);
    public void RequestMinimize() => MinimizeRequested?.Invoke();

    public void ReloadGames()
    {
        Games.Clear();
        foreach (var group in _store.LoadAll().GroupBy(p => p.Game.Key, StringComparer.OrdinalIgnoreCase))
        {
            var entry = new GameEntry(group.First().Game);
            foreach (var p in group) entry.Set(p);
            Games.Add(entry);
        }
    }

    public GameEntry AddGame(GameId id, int? processId)
    {
        var existing = Games.FirstOrDefault(g => string.Equals(g.Key, id.Key, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            if (processId is not null) existing.ProcessId = processId;
            return existing;
        }

        var entry = new GameEntry(id) { ProcessId = processId };
        foreach (var power in new[] { PowerSource.Battery, PowerSource.AC })
        {
            var p = ProfileDefaults.NewDefault(id, power);
            _store.Save(p);
            entry.Set(p);
        }
        Games.Add(entry);
        _journal.Info($"Игра добавлена: {id.DisplayName} ({Texts.KeyKind(id.Key)}: {id.Key})");
        return entry;
    }

    public void SaveProfile(GameEntry entry, GameProfile profile)
    {
        _store.Save(profile);
        entry.Set(profile);
    }

    public void RefreshPower()
    {
        var now = Win32.GetPowerSource();
        if (now == CurrentPower) return;
        var old = CurrentPower;
        CurrentPower = now;
        if (ActiveSession is not null)
        {
            // PLAN.md §3: never switch the profile mid-game; offer the other one at the next launch.
            _journal.Warn($"Питание сменилось: {Texts.Power(old)} → {Texts.Power(now)}. " +
                          $"Профиль «{Texts.Power(now)}» будет предложен при следующем запуске игры.");
        }
    }
}

public static class ProfileDefaults
{
    public static GameProfile NewDefault(GameId id, PowerSource power) => new(
        id, power, GenerationMode.None, Array.Empty<string>(), null, Array.Empty<RunSummary>(), null, null);

    public static readonly string[] Presets =
    {
        "Выключить размытие в движении (motion blur)",
        "Выключить VSync в игре (требование AFMF 2.1)",
        "Полноэкранный режим вместо окна",
        "Выключить генерацию кадров в меню игры (её заменяет AFMF)",
        "Включить FSR Frame Generation в меню игры",
        "Апскейлинг: FSR Quality или 900p",
        "Ограничить FPS в игре (например, 40 на батарее)",
        "Проверить TAA и резкость, если шлейфы видны без генерации",
    };

    public static IReadOnlyList<string> DefaultsFor(GenerationMode mode) => mode switch
    {
        GenerationMode.Afmf => new[] { Presets[0], Presets[1], Presets[2], Presets[3] },
        GenerationMode.InGame => new[] { Presets[0], Presets[4] },
        _ => new[] { Presets[0] },
    };
}
