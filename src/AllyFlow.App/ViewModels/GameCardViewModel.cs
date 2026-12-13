using System.Collections.ObjectModel;
using AllyFlow.App.Controls;
using AllyFlow.App.Services;
using AllyFlow.Core.Contracts;
using AllyFlow.Core.Sessions;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Media;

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
    private bool? _lastEnabled;
    /// <summary>When the frame check last found AMD AFMF frames of the selected game; cleared when AFMF changes.</summary>
    private DateTimeOffset? _framesSeenAt;
    private string? _switchMessage;
    private DateTimeOffset _switchMessageAt;
    private (AfmfReading, AfmfChange?, FrameGenStatusInfo, bool) _lastAfmfInputs;

    public GameCardViewModel()
    {
        _viewPower = AppServices.State.CurrentPower;
        AppServices.State.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(AppState.SelectedGame):
                    Status = "";
                    _framesSeenAt = null;
                    ClearProbe();
                    _viewPower = AppServices.State.CurrentPower;
                    Refresh();
                    break;
                case nameof(AppState.CurrentPower):
                    OnPropertyChanged(nameof(PowerHint));
                    OnPropertyChanged(nameof(BatteryLabel));
                    OnPropertyChanged(nameof(AcLabel));
                    break;
                case nameof(AppState.Afmf):
                case nameof(AppState.LastAfmfChange):
                    UpdateAfmf();
                    break;
            }
        };
        UpdateAfmf();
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
        ? "Выбор сохраняется в профиле игры. Сам AFMF включается и выключается кнопкой вверху карточки."
        : $"Показан профиль «{Texts.Power(_viewPower)}». Сейчас питание: {Texts.Power(AppServices.State.CurrentPower)}.";

    // ---- Mode of the viewed profile: what suits this game. The driver itself is switched above. ----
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
        Status = "Режим «" + Texts.Mode(m) + "» сохранён в профиле. Драйвер не изменён: AFMF переключается кнопкой вверху.";
        Refresh();
    }

    /// <summary>What to do so the driver and the game menu match the profile's mode.</summary>
    public string ProfileHint
    {
        get
        {
            bool? on = AppServices.State.Afmf.Enabled;
            return ViewMode switch
            {
                GenerationMode.Afmf when on == false =>
                    "В профиле выбран AFMF, а в драйвере он выключен: нажмите «Включить AFMF» вверху. В меню игры выключите её генерацию кадров и VSync.",
                GenerationMode.Afmf =>
                    "В меню игры выключите её генерацию кадров и VSync. AFMF действует на все игры, пока его не выключат.",
                GenerationMode.InGame when on == true =>
                    "В профиле выбрана генерация в игре, а AFMF в драйвере включён: выключите его вверху, чтобы не работали две генерации.",
                GenerationMode.InGame => "Включите генерацию кадров в меню самой игры. AFMF должен быть выключен.",
                _ when on == true => "В профиле выбрано «Без генерации», а AFMF в драйвере включён: выключите его вверху.",
                _ => "Чтобы играть без генерации, выключите её и в меню самой игры.",
            };
        }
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

    // ---- AFMF state (driver value plus evidence for this game) ----
    public FrameGenState AfmfState => _afmf?.State ?? FrameGenState.Unavailable;
    public string AfmfStateText => _afmf?.Title ?? Texts.Missing;
    public string AfmfDetailText => (_afmf?.Detail ?? "") +
        " Настройка AFMF в драйвере AMD глобальная: она действует на все игры.";
    public bool CanConfirmAfmf => _afmf?.State is FrameGenState.OnUnconfirmed or FrameGenState.Working;

    // ---- AFMF switch: the real driver value; permanent, works without a running game ----
    private AfmfReading Reading => AppServices.State.Afmf;
    public bool IsAfmfOn => Reading.Enabled == true;
    public bool CanSwitchAfmf => Reading.CanSwitch && !Checking;
    public string SwitchLabel => IsAfmfOn ? "Выключить AFMF" : "Включить AFMF";

    public string DriverHeadline => Reading.Enabled switch
    {
        true => "AFMF включён",
        false => "AFMF выключен",
        null => "AFMF недоступен",
    };

    public Brush DriverColor => Reading.Enabled switch
    {
        true when AfmfState == FrameGenState.Working => ThemeLookup.Brush("AfStateWorkingBrush", 0xFF4FD1A5),
        true => ThemeLookup.Brush("AfAccentBrush", 0xFF8AA4FF),
        false => ThemeLookup.Brush("AfTextSecondaryBrush", 0xFFA9B0BD),
        null => ThemeLookup.Brush("AfStateUnavailableBrush", 0xFFFF7A6B),
    };

    /// <summary>The newest of: the last switch attempt, the last change seen (by Ally Flow or outside it).</summary>
    public string DriverDetailText
    {
        get
        {
            if (!Reading.CanSwitch)
                return (Reading.Problem ?? "Нет данных от драйвера.") + " AFMF можно переключить вручную в AMD Software: Adrenalin.";
            var change = AppServices.State.LastAfmfChange;
            if (_switchMessage is { } message && (change is null || _switchMessageAt >= change.At)) return message;
            if (change is not null) return Texts.Change(change);
            return "Значение прочитано из драйвера AMD. Пока окно Ally Flow на экране, оно обновляется каждые 4 секунды.";
        }
    }

    /// <summary>Gamepad / button: flips the driver value.</summary>
    public void ToggleAfmf() =>
        SetAfmf(!IsAfmfOn, IsAfmfOn ? "кнопка «Выключить AFMF»" : "кнопка «Включить AFMF»");

    /// <summary>
    /// Sets AFMF in the driver and shows the result under the switch. Null when refused before touching the driver
    /// (a check or a measurement is running); the reason is in <see cref="DriverDetailText"/>.
    /// </summary>
    public AfmfSwitchResult? SetAfmf(bool enabled, string trigger)
    {
        string? refusal = Checking ? "Дождитесь окончания проверки генерации."
            : AppServices.Compare.IsRunning ? "Идёт замер на вкладке «Сравнение». Дождитесь его окончания или отмените замер."
            : null;
        if (refusal is not null)
        {
            ShowSwitchMessage(refusal);
            return null;
        }

        AfmfSwitchResult r;
        try
        {
            r = AppServices.Actions.SetAfmf(enabled, trigger);
        }
        catch (Exception ex)
        {
            AppServices.Journal.Error("Переключение AFMF: " + ex);
            ShowSwitchMessage("Ошибка переключения AFMF. Подробности в журнале.");
            return null;
        }
        string message = Texts.SwitchResult(r, DateTimeOffset.Now, Reading.Problem);
        // A running game may pick AFMF up only after a restart.
        if (r.Outcome == AfmfSwitchOutcome.Changed && enabled && Game is { } game && IsRunning(game))
            message += $" Игра «{game.DisplayName}» уже запущена: если генерация не появится, перезапустите игру.";
        ShowSwitchMessage(message);
        return r;
    }

    private static bool IsRunning(GameEntry game)
    {
        try { return WindowProcessEnumerator.FindRunning(game.Key) is not null; }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }

    /// <summary>Last message shown under the switch, for the top bar's notice.</summary>
    public string? SwitchMessage => _switchMessage;

    private void ShowSwitchMessage(string message)
    {
        _switchMessage = message;
        _switchMessageAt = DateTimeOffset.Now;
        OnPropertyChanged(nameof(DriverDetailText));
    }

    // ---- Rating ----
    public bool HasRating => Profile?.Rating is not null;
    public bool NoRating => !HasRating;
    public int GhostingValue => Profile?.Rating?.Ghosting ?? -1;
    public int ResponsivenessValue => Profile?.Rating?.Responsiveness ?? -1;
    public string RatingText => Texts.Rating(Profile?.Rating);
    public string RatingDateText => Profile?.Rating is { } r ? $"Оценено {r.RatedAt.ToLocalTime():dd.MM.yyyy HH:mm}" : "";

    public string Status { get => _status; set => SetProperty(ref _status, value); }

    /// <summary>Reads the driver now (AFMF and its 2.1 options); the card updates through <see cref="AppState.Afmf"/>.</summary>
    public void RefreshDriver()
    {
        AppServices.State.RefreshAfmf();
        ReadTuning();
        UpdateAfmf();
    }

    /// <summary>Recomputes the AFMF state from the last reading. A changed driver value voids the last frame check.</summary>
    private void UpdateAfmf()
    {
        bool? enabled = Reading.Enabled;
        if (enabled is not null && _lastEnabled is not null && enabled != _lastEnabled)
        {
            _framesSeenAt = null;
            ClearProbe();
        }
        if (enabled is not null) _lastEnabled = enabled;

        var next = FrameGenStatus.Describe(Reading, Profile, _framesSeenAt);
        // Polling calls this every 4 s: raise only when something the card shows has changed.
        var inputs = (Reading, AppServices.State.LastAfmfChange, next, Checking);
        if (_afmf is not null && inputs.Equals(_lastAfmfInputs)) return;
        _lastAfmfInputs = inputs;
        _afmf = next;
        foreach (var name in new[]
                 {
                     nameof(AfmfState), nameof(AfmfStateText), nameof(AfmfDetailText), nameof(CanConfirmAfmf),
                     nameof(IsAfmfOn), nameof(CanSwitchAfmf), nameof(SwitchLabel), nameof(DriverHeadline),
                     nameof(DriverColor), nameof(DriverDetailText), nameof(ProfileHint), nameof(CheckTitle),
                     nameof(CheckDetails), nameof(CheckColor), nameof(LowFpsDetail),
                 })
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
                     nameof(ModeNone), nameof(ModeAfmf), nameof(ModeInGame), nameof(ModeText), nameof(ProfileHint),
                     nameof(SourceFpsValue), nameof(MedianValue), nameof(P99Value),
                     nameof(SourceFpsSourceShort), nameof(MedianSourceShort), nameof(P99SourceShort),
                     nameof(LastRunText), nameof(MissingNotesText), nameof(HasMissingNotes),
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
