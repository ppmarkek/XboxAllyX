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

public sealed class GameCardViewModel : ObservableObject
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
            if (e.PropertyName == nameof(AppState.SelectedGame)) Refresh();
        };
    }

    public ObservableCollection<RecommendationItem> Recommendations { get; } = new();

    private GameEntry? Game => AppServices.State.SelectedGame;
    private GameProfile? Profile => Game?.For(_viewPower);

    public bool HasGame => Game is not null;
    public bool NoGame => Game is null;
    public string Title => Game?.DisplayName ?? "";
    public string KeyText => Game is null ? "" : $"{Game.KeyKindText}: {Game.Key}";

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

    public string PowerHint => _viewPower == AppServices.State.CurrentPower
        ? $"Показан профиль для текущего питания ({Texts.Power(_viewPower)})."
        : $"Показан профиль «{Texts.Power(_viewPower)}». Сейчас питание: {Texts.Power(AppServices.State.CurrentPower)}.";

    public string ModeText => Texts.Mode(Profile?.Mode ?? GenerationMode.None);

    private RunSummary? LastRunForMode =>
        Profile?.Runs.Where(r => r.Mode == Profile.Mode).OrderByDescending(r => r.StartedAt).FirstOrDefault()
        ?? Profile?.Runs.OrderByDescending(r => r.StartedAt).FirstOrDefault();

    public string SourceFpsText => Texts.Metric(LastRunForMode?.SourceFps, "к/с");
    public string SourceFpsSource => LastRunForMode is null
        ? "Замеров ещё не было"
        : $"{Texts.MetricSourceLabel(LastRunForMode.SourceFps)} · {Texts.Mode(LastRunForMode.Mode)} · {LastRunForMode.StartedAt.ToLocalTime():dd.MM HH:mm}";
    public string FrameTimeText =>
        $"{Texts.Metric(LastRunForMode?.FrameTimeMedianMs, "мс")} / {Texts.Metric(LastRunForMode?.FrameTimeP99Ms, "мс")}";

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

    public string AfmfStateText => _afmf?.Title ?? Texts.Missing;
    public string AfmfDetailText => (_afmf?.Detail ?? "") +
        " Пока не подтверждено иное, настройка AFMF считается глобальной для драйвера.";
    public bool CanConfirmAfmf => _afmf?.State is FrameGenState.OnUnconfirmed or FrameGenState.Working;

    public string RatingText => Texts.Rating(Profile?.Rating);
    public string Status { get => _status; set => SetProperty(ref _status, value); }

    public void Refresh()
    {
        AppServices.State.RefreshPower();
        _afmf = FrameGenStatus.Read(Profile);
        RebuildRecommendations();
        foreach (var name in new[]
                 {
                     nameof(HasGame), nameof(NoGame), nameof(Title), nameof(KeyText), nameof(ShowBattery), nameof(ShowAc),
                     nameof(PowerHint), nameof(ModeText), nameof(SourceFpsText), nameof(SourceFpsSource), nameof(FrameTimeText), nameof(MissingNotesText), nameof(HasMissingNotes),
                     nameof(AfmfStateText), nameof(AfmfDetailText), nameof(CanConfirmAfmf), nameof(RatingText),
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
