using System.Collections.ObjectModel;
using AllyFlow.Core.Contracts;
using AllyFlow.Core.Power;
using AllyFlow.Core.Sessions;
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

public enum NoticeLevel { Info, Warning, Error }

/// <summary>Non-blocking message shown above the pages (driver changed, power changed mid-game, apply errors).</summary>
public sealed record Notice(NoticeLevel Level, string Title, string Message);

/// <summary>Shared UI state: library, selected game, active session, AFMF driver value, power and window state.</summary>
public sealed class AppState : ObservableObject
{
    private readonly IProfileStore _store;
    private readonly ISessionManager _sessions;
    private readonly PowerSourceMonitor _power;
    private readonly JournalService _journal;
    private readonly AfmfChangeTracker _afmfTracker = new();
    private GameEntry? _selected;
    private ActiveSessionInfo? _active;
    private AfmfReading _afmf = AfmfReading.NotRead;
    private PowerSource _currentPower;
    private bool _isForeground = true;
    private Notice? _notice;

    public AppState(IProfileStore store, ISessionManager sessions, PowerSourceMonitor power, JournalService journal)
    {
        _store = store;
        _sessions = sessions;
        _power = power;
        _journal = journal;
        _currentPower = power.Current;
    }

    public ObservableCollection<GameEntry> Games { get; } = new();

    public GameEntry? SelectedGame { get => _selected; set => SetProperty(ref _selected, value); }

    /// <summary>
    /// Read from <see cref="ISessionManager.GetActiveSession"/>; never set by the UI. Call <see cref="RefreshSession"/>
    /// after any session operation. After a restart this is the session adopted by crash recovery.
    /// </summary>
    public ActiveSessionInfo? ActiveSession { get => _active; private set => SetProperty(ref _active, value); }

    /// <summary>Display name of the active session's game (library name, else the key).</summary>
    public string? ActiveSessionName => ActiveSession is { } s ? FindGame(s.GameKey)?.DisplayName ?? s.GameKey : null;

    /// <summary>
    /// Last reading of the driver's AFMF setting. Refreshed by <see cref="RefreshAfmf"/> (status polling while the window
    /// is in front) and by <see cref="NoteAfmfAction"/> after every app action that may write AFMF. UI thread only.
    /// </summary>
    public AfmfReading Afmf { get => _afmf; private set => SetProperty(ref _afmf, value); }

    /// <summary>Last AFMF change seen since Ally Flow started, with who made it; null if none.</summary>
    public AfmfChange? LastAfmfChange => _afmfTracker.LastChange;

    /// <summary>Reads AFMF from the driver. A change Ally Flow did not make is journaled as an outside change.</summary>
    public void RefreshAfmf()
    {
        var reading = FrameGenStatus.ReadDriver();
        var change = _afmfTracker.Observe(reading.Enabled, DateTimeOffset.Now);
        Afmf = reading;
        if (change is null) return;
        _journal.Warn($"AFMF {(change.Enabled ? "включён" : "выключен")} вне Ally Flow (замечено в {change.At.ToLocalTime():HH:mm:ss}): " +
                      "его переключили AMD Software, Armoury Crate SE или другая программа.");
        OnPropertyChanged(nameof(LastAfmfChange));
    }

    /// <summary>Reads AFMF right after an app action that may have written it; a change is credited to Ally Flow.</summary>
    /// <param name="trigger">What the app did, shown in the UI, e.g. «кнопка «Включить AFMF»».</param>
    /// <param name="before">Value the action read before writing, when it has one.</param>
    public void NoteAfmfAction(string trigger, bool? before = null)
    {
        var reading = FrameGenStatus.ReadDriver();
        var change = _afmfTracker.NoteAppAction(reading.Enabled, DateTimeOffset.Now, trigger, before);
        Afmf = reading;
        if (change is not null) OnPropertyChanged(nameof(LastAfmfChange));
    }

    public PowerSource CurrentPower { get => _currentPower; private set => SetProperty(ref _currentPower, value); }

    /// <summary>False when the window is minimized or not in the foreground.</summary>
    public bool IsForeground { get => _isForeground; set => SetProperty(ref _isForeground, value); }

    /// <summary>Current non-blocking message, or null.</summary>
    public Notice? Notice { get => _notice; private set => SetProperty(ref _notice, value); }

    /// <summary>Raised to switch the main tab (tags: library, card, compare, journal, settings).</summary>
    public event Action<string>? NavigateRequested;
    public event Action? MinimizeRequested;

    public void RequestNavigate(string tag) => NavigateRequested?.Invoke(tag);
    public void RequestMinimize() => MinimizeRequested?.Invoke();

    public void ShowNotice(NoticeLevel level, string title, string message) => Notice = new Notice(level, title, message);
    public void DismissNotice() => Notice = null;

    public GameEntry? FindGame(string key) =>
        Games.FirstOrDefault(g => string.Equals(g.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>Re-reads the active session from the session manager and tells the power monitor whether a game runs.</summary>
    public void RefreshSession()
    {
        ActiveSessionInfo? s;
        try { s = _sessions.GetActiveSession(); }
        catch (Exception ex)
        {
            _journal.Error("Не удалось прочитать состояние сессии: " + ex.Message);
            s = null;
        }
        if (s is not null) _power.BeginGameSession();
        else _power.EndGameSession();
        if (Equals(s, ActiveSession)) return;
        ActiveSession = s;
        OnPropertyChanged(nameof(ActiveSessionName));
    }

    public void ReloadGames()
    {
        Games.Clear();
        foreach (var group in _store.LoadAll().GroupBy(p => p.Game.Key, StringComparer.OrdinalIgnoreCase))
        {
            var entry = new GameEntry(group.First().Game);
            foreach (var p in group) entry.Set(p);
            Games.Add(entry);
        }
        OnPropertyChanged(nameof(ActiveSessionName));
    }

    public GameEntry AddGame(GameId id, int? processId)
    {
        var existing = FindGame(id.Key);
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
        OnPropertyChanged(nameof(ActiveSessionName));
        _journal.Info($"Игра добавлена: {id.DisplayName} ({Texts.KeyKind(id.Key)}: {id.Key})");
        return entry;
    }

    public void SaveProfile(GameEntry entry, GameProfile profile)
    {
        _store.Save(profile);
        entry.Set(profile);
    }

    /// <summary>Polls the power monitor now (it also polls itself every few seconds).</summary>
    public void RefreshPower()
    {
        _power.Poll(); // raises PowerSourceChanged → OnPowerSourceChanged when it changed
        CurrentPower = _power.Current;
    }

    /// <summary>Called on the UI thread by the composition root when <see cref="PowerSourceMonitor"/> reports a change.</summary>
    public void OnPowerSourceChanged(PowerSourceChangedEventArgs e)
    {
        CurrentPower = e.Current;
        if (!e.DuringGameSession)
        {
            _journal.Info($"Питание сменилось: {Texts.Power(e.Previous)} → {Texts.Power(e.Current)}.");
            return;
        }
        // PLAN.md §3: never switch the profile mid-game; offer the other one at the next launch.
        string msg = $"Питание сменилось во время игры: {Texts.Power(e.Previous)} → {Texts.Power(e.Current)}. " +
                     $"Текущие настройки не меняются, чтобы не было рывка. При следующем запуске игры будет предложен профиль «{Texts.Power(e.Current)}».";
        _journal.Warn(msg);
        ShowNotice(NoticeLevel.Info, "Питание сменилось", msg);
    }

    /// <summary>
    /// Call when a game is about to be launched/measured. If power changed during the previous game, says which profile
    /// is used now and clears the suggestion.
    /// </summary>
    public void ConsumeNextLaunchSuggestion(string gameName)
    {
        if (_power.NextLaunchSuggestion is not { } suggested) return;
        _power.AcknowledgeSuggestion();
        ShowNotice(NoticeLevel.Info, "Профиль по питанию",
            $"Питание сменилось во время прошлой игры. Для {gameName} используется профиль «{Texts.Power(suggested)}».");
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
