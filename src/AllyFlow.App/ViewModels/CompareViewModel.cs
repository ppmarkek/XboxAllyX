using System.Collections.ObjectModel;
using AllyFlow.App.Services;
using AllyFlow.Core.Contracts;
using AllyFlow.Metrics.PresentMon;
using AllyFlow.Metrics.Stats;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;

namespace AllyFlow.App.ViewModels;

public sealed record MetricRow(string Label, string Value, string Source);

public sealed class RunItem : ObservableObject
{
    private QualityRating? _rating;

    public RunItem(int number, RunSummary summary, SessionApplyResult? apply)
    {
        Number = number;
        Summary = summary;
        Header = $"Прогон {number} · {Texts.Mode(summary.Mode)} · {Texts.Power(summary.Power)} · " +
                 $"{summary.StartedAt.ToLocalTime():HH:mm} · {summary.Duration.TotalSeconds:0} с";
        ApplyText = apply is null ? "" : "Настройки: " + Texts.ApplyResult(apply.Value);
        Metrics = new[]
        {
            Row("Исходный FPS", summary.SourceFps, "к/с"),
            Row("Кадр, медиана", summary.FrameTimeMedianMs, "мс"),
            Row("Кадр, 99-й перц.", summary.FrameTimeP99Ms, "мс"),
            Row("Отображаемый FPS", summary.DisplayedFps, "к/с"),
            Row("Загрузка GPU", summary.GpuUsagePercent, "%", "0"),
            Row("Температура GPU", summary.GpuTemperatureC, "°C", "0"),
            Row("Мощность чипа", summary.ChipPowerW, "Вт"),
            Row("Мощность системы", summary.SystemPowerW, "Вт"),
        };
        var notes = summary.Notes ?? Array.Empty<string>();
        NotesText = notes.Count == 0 ? "" : "Результат замера\n" + string.Join("\n", notes.Select(n => "• " + n));
    }

    /// <summary>Run without frame capture (PresentMon missing / no rights): all metrics missing, rated by hand.</summary>
    public static RunSummary ManualSummary(int pid, string processName, TimeSpan duration, GenerationMode mode,
        PowerSource power, string reason)
    {
        var m = MetricValue<double>.Missing;
        return new RunSummary(processName, pid, DateTimeOffset.Now, duration, power, mode, m, m, m, m, m, m, m, m,
            [reason, "Замер не выполнялся: оцените шлейфы и отклик вручную и сохраните победителя."]);
    }

    private static MetricRow Row(string label, MetricValue<double> v, string unit, string format = "0.0") =>
        new(label, Texts.Metric(v, unit, format), Texts.Has(v) ? Texts.Source(v.Source) : "");

    public int Number { get; }
    public RunSummary Summary { get; }
    public string Header { get; }
    public string ApplyText { get; }
    public IReadOnlyList<MetricRow> Metrics { get; }
    /// <summary>Why values show «—» (from <see cref="RunSummary.Notes"/>); empty if none.</summary>
    public string NotesText { get; }
    public bool HasNotes => NotesText.Length > 0;

    public QualityRating? Rating
    {
        get => _rating;
        set
        {
            if (!SetProperty(ref _rating, value)) return;
            OnPropertyChanged(nameof(RatingText));
            OnPropertyChanged(nameof(Advice));
            OnPropertyChanged(nameof(GhostingValue));
            OnPropertyChanged(nameof(ResponsivenessValue));
            OnPropertyChanged(nameof(HasRating));
            OnPropertyChanged(nameof(NoRating));
        }
    }

    public string RatingText => Texts.Rating(Rating);
    public string Advice => MotionAdvice.For(Summary.Mode, Summary.SourceFps.Value,
        Summary.FrameTimeMedianMs.Value, Summary.FrameTimeP99Ms.Value, Rating?.Ghosting, Rating?.Responsiveness);
    public bool HasRating => Rating is not null;
    public bool NoRating => Rating is null;
    public int GhostingValue => Rating?.Ghosting ?? -1;
    public int ResponsivenessValue => Rating?.Responsiveness ?? -1;

    /// <summary>Run card header: «Прогон 1», the full mode name and a power/time line.</summary>
    public string NumberText => $"Прогон {Number}";
    public string ModeTitle => Texts.Mode(Summary.Mode);
    public string SubLine => $"{Texts.Power(Summary.Power)} · {Summary.StartedAt.ToLocalTime():HH:mm} · {Summary.Duration.TotalSeconds:0} с";
    public bool HasApplyText => ApplyText.Length > 0;
}

/// <summary>Compare wizard: A starts a measurement, B reverts the previous settings, then rate and save a winner.</summary>
public sealed class CompareViewModel : ObservableObject
{
    private readonly DispatcherQueueTimer _progressTimer;
    private GenerationMode _testMode = GenerationMode.Afmf;
    private int _durationSec;
    private bool _isRunning;
    private string _status = "Выберите режим и нажмите «Начать замер».";
    private string _processText = "";
    private string _captureWarning = "";
    private double _progress;
    private DateTimeOffset _runStarted;
    private CancellationTokenSource? _cts;
    private RunItem? _ratingTarget;
    private int _ghosting = -1;
    private int _responsiveness = -1;
    private bool? _minimize;
    private int _runCounter;
    private bool _captureNeedsElevation;

    public CompareViewModel(DispatcherQueue ui)
    {
        _durationSec = AppServices.Settings.Current.MeasurementSeconds;
        _minimize = AppServices.Settings.Current.MinimizeDuringMeasurement;
        _progressTimer = ui.CreateTimer();
        _progressTimer.Interval = TimeSpan.FromMilliseconds(500);
        _progressTimer.Tick += (_, _) => UpdateProgress();
        Runs.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasRuns));

        AppServices.State.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppState.SelectedGame)) OnGameChanged();
            if (e.PropertyName == nameof(AppState.ActiveSession)) OnPropertyChanged(nameof(CanRevert));
            // Stop UI updates while minimized / in background; resume on return.
            if (e.PropertyName == nameof(AppState.IsForeground))
            {
                if (AppServices.State.IsForeground && IsRunning) { UpdateProgress(); _progressTimer.Start(); }
                else _progressTimer.Stop();
            }
        };
    }

    public ObservableCollection<RunItem> Runs { get; } = new();
    private GameEntry? Game => AppServices.State.SelectedGame;

    public string Title => Game is null ? "Сравнение режимов" : $"Сравнение · {Game.DisplayName}";

    /// <summary>Wizard step: 1 mode, 2 measuring, 3 rating.</summary>
    public int Step => IsRunning ? 2 : HasRatingTarget ? 3 : 1;

    /// <summary>B reverts only when the app applied something (running measurement or active session); otherwise B is «Назад».</summary>
    public bool CanRevert => IsRunning || AppServices.State.ActiveSession is not null;

    public bool HasRuns => Runs.Count > 0;

    /// <summary>Countdown while measuring, e.g. «0:42».</summary>
    public string RemainingText
    {
        get
        {
            if (!IsRunning) return "";
            var left = TimeSpan.FromSeconds(Math.Max(0, _durationSec - (DateTimeOffset.Now - _runStarted).TotalSeconds));
            return $"{(int)left.TotalMinutes}:{left.Seconds:00}";
        }
    }
    public bool HasGame => Game is not null;
    public bool NoGame => Game is null;

    public string ProcessText { get => _processText; private set => SetProperty(ref _processText, value); }

    /// <summary>Russian reason why frames cannot be captured on this PC, or empty. Manual rating still works.</summary>
    public string CaptureWarning { get => _captureWarning; private set { if (SetProperty(ref _captureWarning, value)) OnPropertyChanged(nameof(HasCaptureWarning)); } }
    public bool HasCaptureWarning => CaptureWarning.Length > 0;
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public double Progress { get => _progress; private set => SetProperty(ref _progress, value); }

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (!SetProperty(ref _isRunning, value)) return;
            OnPropertyChanged(nameof(IsIdle));
            OnPropertyChanged(nameof(Step));
            OnPropertyChanged(nameof(CanRevert));
            OnPropertyChanged(nameof(RemainingText));
        }
    }
    public bool IsIdle => !IsRunning;

    public bool? TestNone { get => _testMode == GenerationMode.None; set => SetTest(value, GenerationMode.None); }
    public bool? TestAfmf { get => _testMode == GenerationMode.Afmf; set => SetTest(value, GenerationMode.Afmf); }
    public bool? TestInGame { get => _testMode == GenerationMode.InGame; set => SetTest(value, GenerationMode.InGame); }
    public bool IsInGameHintVisible => _testMode == GenerationMode.InGame;
    public bool IsAfmfHintVisible => _testMode == GenerationMode.Afmf;

    public bool? Dur30 { get => _durationSec == 30; set => SetDuration(value, 30); }
    public bool? Dur60 { get => _durationSec == 60; set => SetDuration(value, 60); }
    public bool? Dur90 { get => _durationSec == 90; set => SetDuration(value, 90); }

    public bool? MinimizeDuringRun
    {
        get => _minimize;
        set
        {
            if (!SetProperty(ref _minimize, value)) return;
            var s = AppServices.Settings.Current.Clone();
            s.MinimizeDuringMeasurement = value == true;
            AppServices.Settings.Save(s);
        }
    }

    // Rating step
    public RunItem? RatingTarget
    {
        get => _ratingTarget;
        private set
        {
            if (!SetProperty(ref _ratingTarget, value)) return;
            _ghosting = value?.Rating?.Ghosting ?? -1;
            _responsiveness = value?.Rating?.Responsiveness ?? -1;
            OnPropertyChanged(nameof(HasRatingTarget));
            OnPropertyChanged(nameof(RatingTargetHeader));
            OnPropertyChanged(nameof(Step));
            RaiseRating();
        }
    }
    public bool HasRatingTarget => RatingTarget is not null;
    public string RatingTargetHeader => RatingTarget?.Header ?? "";

    /// <summary>0..3, -1 = not rated yet (bound to RatingSelector.Value).</summary>
    public int Ghosting
    {
        get => _ghosting;
        set { value = value is >= 0 and <= 3 ? value : -1; if (_ghosting != value) { _ghosting = value; RaiseRating(); } }
    }

    /// <summary>0..3, -1 = not rated yet (bound to RatingSelector.Value).</summary>
    public int Responsiveness
    {
        get => _responsiveness;
        set { value = value is >= 0 and <= 3 ? value : -1; if (_responsiveness != value) { _responsiveness = value; RaiseRating(); } }
    }
    public string GhostingText => _ghosting < 0 ? "" : Texts.Ghosting(_ghosting);
    public string ResponsivenessText => _responsiveness < 0 ? "" : Texts.Responsiveness(_responsiveness);

    public bool FindProcess()
    {
        if (Game is null) { ProcessText = ""; return false; }
        try
        {
            var p = WindowProcessEnumerator.FindRunning(Game.Key);
            Game.ProcessId = p?.ProcessId;
            ProcessText = p is null
                ? "Игра не найдена среди запущенных окон. Запустите её и нажмите «Найти процесс игры»."
                : $"Процесс: {p.ProcessName}.exe, PID {p.ProcessId}";
            return p is not null;
        }
        catch (Exception ex)
        {
            ProcessText = "Ошибка поиска процесса: " + ex.Message;
            return false;
        }
    }

    public async Task StartAsync()
    {
        if (IsRunning) return;
        if (AppServices.GameCard.Checking) { Status = "Дождитесь проверки AFMF."; return; }
        AppServices.GameCard.ClearProbe();
        var game = Game;
        if (game is null) { Status = "Сначала выберите игру в библиотеке."; return; }
        if (!FindProcess() || game.ProcessId is not int pid)
        {
            Status = "Замер невозможен: игра не запущена.";
            return;
        }

        var state = AppServices.State;
        if (state.ActiveSession is { } active && !string.Equals(active.GameKey, game.Key, StringComparison.OrdinalIgnoreCase))
        {
            Status = $"Идёт сессия другой игры ({state.ActiveSessionName}). Сначала восстановите её настройки.";
            return;
        }

        state.RefreshPower();
        var power = state.CurrentPower;
        var profile = game.GetOrCreate(power) with { Mode = _testMode };
        var apply = AppServices.Actions.Apply(game, profile, pid);

        bool canMeasure = apply switch
        {
            SessionApplyResult.Applied or SessionApplyResult.AlreadyInDesiredState => true,
            // Without ADLX we can still measure modes that need AFMF off, but we cannot change anything.
            SessionApplyResult.Unavailable => _testMode != GenerationMode.Afmf,
            _ => false,
        };
        if (!canMeasure)
        {
            Status = "Замер не начат: " + (AppServices.Actions.LastApplyError ?? Texts.ApplyResult(apply) + ".");
            return;
        }

        var duration = TimeSpan.FromSeconds(_durationSec);
        RefreshCaptureWarning();
        if (HasCaptureWarning)
        {
            AddManualRun(pid, game, duration, power, apply, CaptureWarning);
            return;
        }
        using var capture = new CancellationTokenSource();
        _cts = capture;
        _runStarted = DateTimeOffset.Now;
        IsRunning = true;
        Progress = 0;
        Status = $"Идёт замер «{Texts.Mode(_testMode)}» ({_durationSec} с). Пройдите повторяемый маршрут в игре.";
        if (state.IsForeground) _progressTimer.Start();
        if (MinimizeDuringRun == true) state.RequestMinimize();

        try
        {
            var summary = await AppServices.Metrics.MeasureAsync(pid, duration, _testMode, power, capture.Token);
            // Cancellation can race with a result queued on the UI thread.
            if (capture.IsCancellationRequested || !ReferenceEquals(game, Game)) return;
            var item = new RunItem(++_runCounter, summary, apply);
            Runs.Insert(0, item);
            RatingTarget = item;
            Status = "Замер завершён. Оцените шлейфы и отклик, затем сохраните победителя. Кнопка B вернёт прежние настройки.";
            AppServices.Journal.Info($"Замер {item.Header}: исходный FPS {Texts.Metric(summary.SourceFps, "к/с")}.");
        }
        catch (Exception) when (capture.IsCancellationRequested || !ReferenceEquals(game, Game))
        {
            // Cancel, Revert or OnGameChanged already set the current status.
        }
        catch (OperationCanceledException)
        {
            Status = "Замер отменён.";
        }
        catch (PresentMonException ex)
        {
            var reason = Texts.CaptureError(ex);
            AppServices.Journal.Error("Замер не удался: " + reason + (ex.StandardError is { Length: > 0 } se ? " " + se.Trim() : ""));
            AddManualRun(pid, game, duration, power, apply, reason);
        }
        catch (Exception ex)
        {
            Status = "Замер не удался: " + ex.Message;
            AppServices.Journal.Error("Замер не удался: " + ex.Message);
        }
        finally
        {
            _progressTimer.Stop();
            Progress = 0;
            _cts = null;
            IsRunning = false;
        }
    }

    public void Cancel()
    {
        if (_cts is null) return;
        Status = "Замер отменён.";
        _cts.Cancel();
    }

    private void AddManualRun(int pid, GameEntry game, TimeSpan duration, PowerSource power, SessionApplyResult apply, string reason)
    {
        string name = game.DisplayName;
        try { using var p = System.Diagnostics.Process.GetProcessById(pid); name = p.ProcessName; } catch { /* exited */ }
        var item = new RunItem(++_runCounter, RunItem.ManualSummary(pid, name, duration, _testMode, power, reason), apply);
        Runs.Insert(0, item);
        RatingTarget = item;
        Status = $"Замер кадров не выполнен (причина в прогоне {item.Number}). Режим «{Texts.Mode(_testMode)}»: {Texts.ApplyResult(apply)}. " +
                 "Поиграйте в этом режиме, оцените шлейфы и отклик и сохраните победителя.";
        AppServices.Journal.Warn($"Прогон без замера ({Texts.Mode(_testMode)}): {reason}");
    }

    private void RefreshCaptureWarning()
    {
        try { CaptureWarning = AppServices.MeasurementUnavailableReason() ?? ""; }
        catch (Exception ex) { CaptureWarning = "Не удалось проверить PresentMon: " + ex.Message; }
        bool needs = HasCaptureWarning && AppServices.CaptureNeedsElevation();
        if (needs != _captureNeedsElevation)
        {
            _captureNeedsElevation = needs;
            OnPropertyChanged(nameof(CaptureNeedsElevation));
        }
    }

    /// <summary>Frames are not captured only for lack of administrator rights; a restart with «Да» in the prompt fixes it.</summary>
    public bool CaptureNeedsElevation => _captureNeedsElevation;

    public void RestartElevated()
    {
        if (IsRunning) return;
        var r = Elevation.RestartElevated(Game?.Key, out string? error);
        if (r == Elevation.RelaunchResult.Declined) Status = "Права не получены: в запросе Windows выбрано «Нет».";
        else if (r == Elevation.RelaunchResult.Failed) Status = "Не удалось перезапустить: " + error;
    }

    /// <summary>B: cancel a running measurement and restore the settings that were active before.</summary>
    public bool Revert()
    {
        bool hadSomething = IsRunning || AppServices.State.ActiveSession is not null;
        Cancel();
        if (!hadSomething) return false;
        var r = AppServices.Actions.EndSession();
        Status = "Возврат настроек: " + Texts.RestoreResult(r) + ".";
        return true;
    }

    public void SaveRating()
    {
        if (RatingTarget is null) return;
        if (_ghosting < 0 || _responsiveness < 0)
        {
            Status = "Выберите оценку шлейфов и отклика.";
            return;
        }
        RatingTarget.Rating = new QualityRating(_ghosting, _responsiveness, null, DateTimeOffset.Now);
        Status = $"Оценка сохранена для «{RatingTarget.Header}».";
    }

    public void SelectForRating(RunItem item) => RatingTarget = item;

    public void SaveWinner(RunItem item)
    {
        var game = Game;
        if (game is null || !Runs.Contains(item)) return;
        if (item.Rating is null && ReferenceEquals(item, RatingTarget) && _ghosting >= 0 && _responsiveness >= 0)
            SaveRating();

        var s = item.Summary;
        var existing = game.GetOrCreate(s.Power);
        var runs = existing.Runs.Concat(Runs.Where(r => r.Summary.Power == s.Power).Select(r => r.Summary))
            .DistinctBy(r => (r.StartedAt, r.Mode)).OrderBy(r => r.StartedAt).ToList();
        var recs = existing.InGameRecommendations.Count > 0 && existing.Mode == s.Mode
            ? existing.InGameRecommendations
            : ProfileDefaults.DefaultsFor(s.Mode);
        string? driver = null;
        try { driver = AppServices.FluidMotion.SelectTargetGpu()?.DriverVersion; } catch { /* optional */ }

        var winner = existing with
        {
            Mode = s.Mode,
            Runs = runs,
            Rating = item.Rating ?? (existing.Mode == s.Mode ? existing.Rating : null),
            InGameRecommendations = recs,
            DriverVersionAtTest = driver ?? existing.DriverVersionAtTest,
        };
        AppServices.State.SaveProfile(game, winner);
        AppServices.Journal.Info($"{game.DisplayName}: победитель для «{Texts.Power(s.Power)}» — {Texts.Mode(s.Mode)}.");
        Status = $"Сохранено: «{Texts.Mode(s.Mode)}» для профиля «{Texts.Power(s.Power)}»." +
                 (item.Rating is null ? " Оценки у прогона нет." : "");
    }

    private void OnGameChanged()
    {
        Cancel();
        Status = "";
        Runs.Clear();
        RatingTarget = null;
        _runCounter = 0;
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(HasGame));
        OnPropertyChanged(nameof(NoGame));
        FindProcess();
    }

    public void OnShown()
    {
        if (!IsRunning && Game is { } selected)
            SetTest(true, selected.GetOrCreate(AppServices.State.CurrentPower).Mode);
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(HasGame));
        OnPropertyChanged(nameof(NoGame));
        if (!IsRunning) FindProcess();
        RefreshCaptureWarning();
    }

    private void UpdateProgress()
    {
        if (!IsRunning) return;
        var elapsed = (DateTimeOffset.Now - _runStarted).TotalSeconds;
        Progress = Math.Clamp(elapsed / Math.Max(1, _durationSec) * 100, 0, 100);
        OnPropertyChanged(nameof(RemainingText));
    }

    private void SetTest(bool? v, GenerationMode m)
    {
        if (v != true || _testMode == m) return;
        _testMode = m;
        OnPropertyChanged(nameof(TestNone));
        OnPropertyChanged(nameof(TestAfmf));
        OnPropertyChanged(nameof(TestInGame));
        OnPropertyChanged(nameof(IsInGameHintVisible));
        OnPropertyChanged(nameof(IsAfmfHintVisible));
    }

    private void SetDuration(bool? v, int sec)
    {
        if (v != true || _durationSec == sec) return;
        _durationSec = sec;
        OnPropertyChanged(nameof(Dur30));
        OnPropertyChanged(nameof(Dur60));
        OnPropertyChanged(nameof(Dur90));
        var s = AppServices.Settings.Current.Clone();
        s.MeasurementSeconds = sec;
        AppServices.Settings.Save(s);
    }

    /// <summary>X while idle: next mode (без генерации → AFMF → в игре → …).</summary>
    public void CycleTestMode()
    {
        if (IsRunning) return;
        var next = _testMode switch
        {
            GenerationMode.None => GenerationMode.Afmf,
            GenerationMode.Afmf => GenerationMode.InGame,
            _ => GenerationMode.None,
        };
        SetTest(true, next);
    }

    private void RaiseRating()
    {
        foreach (var n in new[] { nameof(Ghosting), nameof(Responsiveness), nameof(GhostingText), nameof(ResponsivenessText) })
            OnPropertyChanged(n);
    }
}
