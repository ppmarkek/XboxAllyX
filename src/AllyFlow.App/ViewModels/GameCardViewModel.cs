using System.Collections.ObjectModel;
using AllyFlow.App.Services;
using AllyFlow.Core.Contracts;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AllyFlow.App.ViewModels;

public sealed class RecommendationItem : ObservableObject
{
    private readonly Action _changed;
    private bool? _isChecked;

    public RecommendationItem(string text, bool isChecked, Action changed)
    {
        Text = text;
        _isChecked = isChecked;
        _changed = changed;
    }

    public string Text { get; }

    public bool? IsChecked
    {
        get => _isChecked;
        set { if (SetProperty(ref _isChecked, value)) _changed(); }
    }
}

public sealed partial class GameCardViewModel : ObservableObject
{
    private PowerSource _viewPower;
    private bool _suppress;
    private FrameGenStatusInfo? _afmf;
    private string _status = "";

    public GameCardViewModel()
    {
        _viewPower = AppServices.State.CurrentPower;
        AppServices.State.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppState.SelectedGame))
            {
                Status = "";
                ClearProbe();
                _viewPower = AppServices.State.CurrentPower;
                Refresh();
            }
            else if (e.PropertyName == nameof(AppState.CurrentPower))
            {
                OnPropertyChanged(nameof(PowerHint));
                OnPropertyChanged(nameof(BatteryLabel));
                OnPropertyChanged(nameof(AcLabel));
            }
        };
    }

    public ObservableCollection<RecommendationItem> Recommendations { get; } = new();

    private GameEntry? Game => AppServices.State.SelectedGame;
    private GameProfile? Profile => Game?.For(_viewPower);

    public bool HasGame => Game is not null;
    public bool NoGame => Game is null;
    public string Title => Game?.DisplayName ?? "";
    public string KeyText => Game is null ? "" : $"{Game.KeyKindText}: {Game.Key}";
    public string GameKey => Game?.Key ?? "";

    // ---- Power source segments; the current source carries «· сейчас» so it reads without the dot. ----
    public bool? ShowBattery
    {
        get => _viewPower == PowerSource.Battery;
        set { if (value == true && _viewPower != PowerSource.Battery) { _viewPower = PowerSource.Battery; Refresh(); } }
    }

    public bool? ShowAc
    {
        get => _viewPower == PowerSource.AC;
        set { if (value == true && _viewPower != PowerSource.AC) { _viewPower = PowerSource.AC; Refresh(); } }
    }

    public string BatteryLabel => AppServices.State.CurrentPower == PowerSource.Battery ? "Батарея · сейчас" : "Батарея";
    public string AcLabel => AppServices.State.CurrentPower == PowerSource.AC ? "Сеть · сейчас" : "Сеть";

    public string PowerHint => _viewPower == AppServices.State.CurrentPower
        ? "Выбор сохраняет профиль. Запустите игру и примените режим кнопкой ниже. Замер не нужен."
        : $"Показан профиль «{Texts.Power(_viewPower)}». Сейчас питание: {Texts.Power(AppServices.State.CurrentPower)}.";

    // ---- Mode of the viewed profile (moved here from the library) ----
    private GenerationMode ViewMode => Profile?.Mode ?? GenerationMode.None;
    public bool? ModeNone { get => ViewMode == GenerationMode.None; set => SetMode(value, GenerationMode.None); }
    public bool? ModeAfmf { get => ViewMode == GenerationMode.Afmf; set => SetMode(value, GenerationMode.Afmf); }
    public bool? ModeInGame { get => ViewMode == GenerationMode.InGame; set => SetMode(value, GenerationMode.InGame); }
    public string ModeText => Texts.Mode(ViewMode);

    private void SetMode(bool? value, GenerationMode m)
    {
        if (value != true || Game is null) return;
        var current = Game.GetOrCreate(_viewPower);
        if (current.Mode == m) return;
        AppServices.State.SaveProfile(Game, current with { Mode = m, Rating = null });
        AppServices.Journal.Info($"{Game.DisplayName}: профиль «{Texts.Power(_viewPower)}» — {Texts.Mode(m)}.");
        Status = "Выбран режим «" + Texts.Mode(m) + "». Драйвер пока не изменён.";
        Refresh();
    }

    // ---- Last run ----
    private RunSummary? LastRunForMode =>
        Profile?.Runs.Where(r => r.Mode == Profile.Mode).OrderByDescending(r => r.StartedAt).FirstOrDefault()
        ?? Profile?.Runs.OrderByDescending(r => r.StartedAt).FirstOrDefault();

    /// <summary>Big numbers: value only (unit lives in the label), «—» when there is no reliable counter.</summary>
    public string SourceFpsValue => Texts.Metric(LastRunForMode?.SourceFps, "");
    public string MedianValue => Texts.Metric(LastRunForMode?.FrameTimeMedianMs, "");
    public string P99Value => Texts.Metric(LastRunForMode?.FrameTimeP99Ms, "");
    public string SourceFpsSourceShort => ShortSource(LastRunForMode?.SourceFps);
    public string MedianSourceShort => ShortSource(LastRunForMode?.FrameTimeMedianMs);
    public string P99SourceShort => ShortSource(LastRunForMode?.FrameTimeP99Ms);

    private static string ShortSource(MetricValue<double>? v) => Texts.Has(v) ? Texts.Source(v!.Source) : "нет счётчика";

    public string LastRunText => LastRunForMode is not { } r
        ? "Замеров ещё не было. Нажмите «Сравнить режимы»."
        : $"Последний замер: {Texts.Mode(r.Mode)} · {r.StartedAt.ToLocalTime():dd.MM HH:mm}";

    /// <summary>Notes of the last run, shown when one of the values above is «—».</summary>
    public string MissingNotesText
    {
        get
        {
            var r = LastRunForMode;
            if (r?.Notes is not { Count: > 0 } notes) return "";
            bool anyMissing = !Texts.Has(r.SourceFps) || !Texts.Has(r.FrameTimeMedianMs) || !Texts.Has(r.FrameTimeP99Ms);
            return anyMissing ? "Почему «—»: " + string.Join(" ", notes) : "";
        }
    }
    public bool HasMissingNotes => MissingNotesText.Length > 0;

    // ---- AFMF ----
    public FrameGenState AfmfState => _afmf?.State ?? FrameGenState.Unavailable;
    public string AfmfStateText => _afmf?.Title ?? Texts.Missing;
    public string AfmfDetailText => (_afmf?.Detail ?? "") +
        " Пока не подтверждено иное, настройка AFMF считается глобальной для драйвера.";
    public bool CanConfirmAfmf => _afmf?.State is FrameGenState.OnUnconfirmed or FrameGenState.Working;

    // ---- Rating ----
    public bool HasRating => Profile?.Rating is not null;
    public bool NoRating => !HasRating;
    public int GhostingValue => Profile?.Rating?.Ghosting ?? -1;
    public int ResponsivenessValue => Profile?.Rating?.Responsiveness ?? -1;
    public string RatingText => Texts.Rating(Profile?.Rating);
    public string RatingDateText => Profile?.Rating is { } r ? $"Оценено {r.RatedAt.ToLocalTime():dd.MM.yyyy HH:mm}" : "";

    public string Status { get => _status; set => SetProperty(ref _status, value); }

    public string ApplyLabel => ViewMode == GenerationMode.Afmf ? "Включить AFMF" : "Выключить AFMF";
    public string ApplyHint => ViewMode switch
    {
        GenerationMode.Afmf => "Сначала выключите генерацию в игре и VSync. AFMF меняется для всего драйвера.",
        GenerationMode.InGame => "AFMF будет выключен. Включите генерацию кадров в меню игры самостоятельно.",
        _ => "Чтобы играть без генерации, выключите её и в меню самой игры."
    };

    public void ApplyNow()
    {
        if (Checking) return;
        ClearProbe();
        var game = Game;
        if (game is null) return;
        var state = AppServices.State;
        state.RefreshPower();
        if (_viewPower != state.CurrentPower)
        {
            Status = $"Выберите профиль «{Texts.Power(state.CurrentPower)}» для текущего питания.";
            return;
        }
        if (AppServices.Compare.IsRunning)
        {
            Status = "Сначала завершите замер.";
            return;
        }
        try
        {
            var process = WindowProcessEnumerator.FindRunning(game.Key);
            if (process is null)
            {
                Status = $"Окно «{game.DisplayName}» не найдено. Запустите игру и повторите.";
                return;
            }
            var profile = game.GetOrCreate(_viewPower);
            var result = AppServices.Actions.Apply(game, profile, process.ProcessId);
            RefreshDriver();
            if (result is not (SessionApplyResult.Applied or SessionApplyResult.AlreadyInDesiredState))
                Status = AppServices.Actions.LastApplyError ?? Texts.ApplyResult(result);
            else if (AfmfState == FrameGenState.Unavailable)
                Status = "Драйвер не подтвердил состояние AFMF. Проверьте AMD Software.";
            else if (AfmfState == FrameGenState.Off)
                Status = "AFMF выключен в драйвере.";
            else
                Status = "AFMF включён в драйвере. Проверьте генерацию в оверлее AMD во время игры.";
        }
        catch (Exception ex)
        {
            Status = "Ошибка применения режима. Проверьте журнал.";
            AppServices.Journal.Error(ex.ToString());
        }
    }

    public void RefreshDriver()
    {
        var next = FrameGenStatus.Read(Profile);
        bool changed = next.State != AfmfState;
        if (_afmf == next) return;
        _afmf = next;
        if (changed) ClearProbe();
        foreach (var name in new[] { nameof(AfmfState), nameof(AfmfStateText), nameof(AfmfDetailText), nameof(CanConfirmAfmf) })
            OnPropertyChanged(name);
    }

    public void Refresh()
    {
        AppServices.State.RefreshPower();
        RefreshDriver();
        RebuildRecommendations();
        foreach (var name in new[]
                 {
                     nameof(HasGame), nameof(NoGame), nameof(Title), nameof(KeyText), nameof(GameKey),
                     nameof(ShowBattery), nameof(ShowAc), nameof(BatteryLabel), nameof(AcLabel), nameof(PowerHint),
                     nameof(ModeNone), nameof(ModeAfmf), nameof(ModeInGame), nameof(ModeText), nameof(ApplyLabel), nameof(ApplyHint),
                     nameof(SourceFpsValue), nameof(MedianValue), nameof(P99Value),
                     nameof(SourceFpsSourceShort), nameof(MedianSourceShort), nameof(P99SourceShort),
                     nameof(LastRunText), nameof(MissingNotesText), nameof(HasMissingNotes),
                     nameof(AfmfState), nameof(AfmfStateText), nameof(AfmfDetailText), nameof(CanConfirmAfmf),
                     nameof(HasRating), nameof(NoRating), nameof(GhostingValue), nameof(ResponsivenessValue),
                     nameof(RatingText), nameof(RatingDateText),
                 })
            OnPropertyChanged(name);
    }

    public void ConfirmAfmfManually()
    {
        if (Game is null) return;
        var p = Game.GetOrCreate(_viewPower) with { AfmfManuallyConfirmedAt = DateTimeOffset.Now };
        AppServices.State.SaveProfile(Game, p);
        AppServices.Journal.Info($"{Game.DisplayName}: работа AFMF подтверждена вручную ({Texts.Power(_viewPower)}).");
        Status = "Отмечено: AFMF работает в этой игре (ручная проверка, с датой).";
        Refresh();
    }

    public void FillDefaults()
    {
        if (Game is null) return;
        var p = Game.GetOrCreate(_viewPower);
        AppServices.State.SaveProfile(Game, p with { InGameRecommendations = ProfileDefaults.DefaultsFor(p.Mode).ToList() });
        Status = $"Пункты заполнены для режима «{Texts.Mode(p.Mode)}».";
        Refresh();
    }

    private void RebuildRecommendations()
    {
        _suppress = true;
        Recommendations.Clear();
        var chosen = Profile?.InGameRecommendations ?? Array.Empty<string>();
        foreach (var text in ProfileDefaults.Presets.Concat(chosen).Distinct())
            Recommendations.Add(new RecommendationItem(text, chosen.Contains(text), OnRecommendationChanged));
        _suppress = false;
    }

    private void OnRecommendationChanged()
    {
        if (_suppress || Game is null) return;
        var list = Recommendations.Where(r => r.IsChecked == true).Select(r => r.Text).ToList();
        AppServices.State.SaveProfile(Game, Game.GetOrCreate(_viewPower) with { InGameRecommendations = list });
        Status = "Сохранено.";
    }
}
