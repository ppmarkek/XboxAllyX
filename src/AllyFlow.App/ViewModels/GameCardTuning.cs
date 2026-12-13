using AllyFlow.App.Controls;
using AllyFlow.App.Services;
using AllyFlow.Core.Adlx;
using Microsoft.UI.Xaml.Media;

namespace AllyFlow.App.ViewModels;

/// <summary>
/// «Настроить AFMF для 25–30 к/с»: the AFMF 2.1 options of the driver (system-wide, like AFMF itself). Best effort: the
/// options can keep more frames generated at a low frame rate, but cannot lower a minimum frame rate the driver enforces.
/// The frame check is how the user finds out whether frames appeared.
/// </summary>
public sealed partial class GameCardViewModel
{
    /// <summary>AMD: AFMF 2 activates from a 50 fps base. ASUS advises 45+ fps on the Ally.</summary>
    public const double AfmfMinBaseFps = 50;

    private AfmfTuning? _tuning;
    private bool _tuningRead;
    private string? _tuningMessage;
    /// <summary>When Ally Flow last switched the low-fps options on; a game started earlier may need a restart.</summary>
    private DateTimeOffset? _lowFpsChangedAt;

    /// <summary>The driver reports at least one of the low-fps options.</summary>
    public bool LowFpsAvailable => _tuning is { } t && !t.Supported(AfmfTuning.LowFps).IsEmpty;
    public bool IsLowFpsOn => _tuning?.IsSetTo(AfmfTuning.LowFps) == true;
    public bool CanSwitchLowFps => LowFpsAvailable && !Checking;
    private static bool HasSavedTuning => AppServices.Settings.Current.AfmfTuningBeforeLowFps is not null;

    public string LowFpsLabel => !IsLowFpsOn ? "Настроить AFMF для 25–30 к/с"
        : HasSavedTuning ? "Вернуть прежние настройки AFMF" : "Вернуть настройки AMD по умолчанию";

    public string LowFpsTitle => !LowFpsAvailable ? "Настройка для 25–30 к/с недоступна"
        : IsLowFpsOn ? "Настройка для 25–30 к/с включена" : "Настройка для 25–30 к/с выключена";

    public Brush LowFpsColor => !LowFpsAvailable ? ThemeLookup.Brush("AfTextSecondaryBrush", 0xFFA9B0BD)
        : IsLowFpsOn ? ThemeLookup.Brush("AfAccentBrush", 0xFF8AA4FF) : ThemeLookup.Brush("AfTextBrush", 0xFFF2F4F8);

    /// <summary>Current driver values, e.g. «В драйвере сейчас: поиск движения — авто; …». Empty when not readable.</summary>
    public string LowFpsValues => LowFpsAvailable ? "В драйвере сейчас: " + Texts.Tuning(_tuning!) + "." : "";
    public bool HasLowFpsValues => LowFpsValues.Length > 0;

    public string LowFpsDetail => _tuningMessage ?? (
        !Reading.CanSwitch ? (Reading.Problem ?? "Нет данных от драйвера AMD.") + " Без AFMF его настройки тоже недоступны."
        : !LowFpsAvailable ? Texts.TuningNotSupported
        : IsLowFpsOn
            ? "Настройки глобальные и действуют на все игры, пока их не вернуть. Перезапустите игру и нажмите «Проверить генерацию»: " +
              "если счётчик AMD станет примерно вдвое выше FPS игры, кадры генерируются."
            : "AMD рассчитывает AFMF на 50 к/с и выше, ASUS для Ally советует от 45. Кнопка ставит в драйвере три настройки AFMF 2.1 " +
              "для низкого FPS: высокий поиск движения, смешивание кадров вместо повтора и пресет «Качество». С ними AFMF может чаще " +
              "генерировать кадры при 25–30 к/с, но шлейфов станет больше, а FPS игры может немного снизиться. Обойти минимальный " +
              "FPS драйвера они не могут: результат покажет «Проверить генерацию».");

    /// <summary>Gamepad / button: switches the low-fps options on, or puts the previous ones back.</summary>
    public void ToggleLowFps() => SetLowFps(!IsLowFpsOn, IsLowFpsOn ? $"кнопка «{LowFpsLabel}»" : "кнопка «Настроить AFMF для 25–30 к/с»");

    /// <summary>Null when refused before touching the driver (a check or a measurement is running).</summary>
    public AfmfTuningResult? SetLowFps(bool lowFps, string trigger)
    {
        string? refusal = Checking ? "Дождитесь окончания проверки генерации."
            : AppServices.Compare.IsRunning ? "Идёт замер на вкладке «Сравнение». Дождитесь его окончания или отмените замер."
            : null;
        if (refusal is not null)
        {
            ShowTuningMessage(refusal);
            return null;
        }

        bool restoringSaved = !lowFps && HasSavedTuning;
        AfmfTuningResult r;
        try
        {
            r = AppServices.Actions.SetLowFpsTuning(lowFps, trigger);
        }
        catch (Exception ex)
        {
            AppServices.Journal.Error("Настройки AFMF 2.1: " + ex);
            ShowTuningMessage("Ошибка при изменении настроек AFMF. Подробности в журнале.");
            return null;
        }

        if (r.Outcome == AfmfTuningOutcome.Changed && lowFps) _lowFpsChangedAt = DateTimeOffset.Now;
        if (r.Outcome != AfmfTuningOutcome.Busy) _tuning = r.After ?? ReadTuningNow();
        _tuningRead = true;
        string message = Texts.TuningResult(r, lowFps, restoringSaved, DateTimeOffset.Now, Reading.Enabled);
        ShowTuningMessage(message);
        return r;
    }

    /// <summary>Re-reads the options; called with every driver refresh (4 s while the window is in front).</summary>
    private void ReadTuning()
    {
        var now = ReadTuningNow();
        if (_tuningRead && Equals(now, _tuning)) return;
        // Changed outside Ally Flow (AMD Software, Armoury Crate SE): the last result line no longer describes the driver.
        if (_tuningRead) _tuningMessage = null;
        _tuning = now;
        _tuningRead = true;
        RaiseTuning();
    }

    private static AfmfTuning? ReadTuningNow()
    {
        try { return AppServices.FluidMotion is IAfmfTuner t ? t.TryGetTuning() : null; }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    private void ShowTuningMessage(string message)
    {
        _tuningMessage = message;
        RaiseTuning();
    }

    private void RaiseTuning()
    {
        foreach (var name in new[]
                 {
                     nameof(LowFpsAvailable), nameof(IsLowFpsOn), nameof(CanSwitchLowFps), nameof(LowFpsLabel), nameof(LowFpsTitle),
                     nameof(LowFpsColor), nameof(LowFpsValues), nameof(HasLowFpsValues), nameof(LowFpsDetail),
                 })
            OnPropertyChanged(name);
    }

    /// <summary>
    /// For a check that found no generated frames at a game frame rate under <see cref="AfmfMinBaseFps"/>: the frame rate
    /// is the most likely reason, so it goes first, with what can still be done. Null at 50 fps and above.
    /// </summary>
    private string? LowFpsAdvice(double? gameFps, DateTimeOffset? gameStarted)
    {
        if (gameFps is not { } fps || fps >= AfmfMinBaseFps) return null;
        var lines = new List<string>
        {
            $"Игра рисует {Fps(fps)} к/с. AMD рассчитывает AFMF 2 на 50 к/с и выше (ASUS для Ally советует от 45): при меньшем " +
            "FPS драйвер может не генерировать кадры, и снять это ограничение программой нельзя.",
        };
        bool startedBeforeTuning = gameStarted is { } gs && _lowFpsChangedAt is { } at && gs < at;
        if (IsLowFpsOn && startedBeforeTuning)
            lines.Add("Настройка для 25–30 к/с включена после запуска игры: перезапустите игру и проверьте снова.");
        else if (IsLowFpsOn)
            lines.Add("Настройка для 25–30 к/с уже включена, а кадров нет: при таком FPS драйвер их не генерирует.");
        else if (LowFpsAvailable)
            lines.Add("Нажмите «Настроить AFMF для 25–30 к/с» ниже, перезапустите игру и проверьте снова.");
        lines.Add("Надёжнее поднять FPS игры до 45–50: снизьте разрешение или качество графики в меню игры, включите апскейлинг " +
                  "(FSR, XeSS), если игра его умеет.");
        lines.Add("Чтобы убедиться, что дело в FPS, проверьте генерацию там, где больше 50 к/с (лёгкая игра или минимальная графика): " +
                  "если там кадры есть, AFMF и проверка работают.");
        lines.Add("Генерацию при любом FPS умеет Lossless Scaling (платная программа в Steam), но артефактов у неё больше.");
        return string.Join("\n", lines.Select(l => "• " + l));
    }

    /// <summary>The options for the check's evidence line.</summary>
    private string TuningEvidence() => _tuning is { } t && LowFpsAvailable
        ? "настройки AFMF 2.1: " + Texts.Tuning(t, true) + (IsLowFpsOn ? " (для 25–30 к/с)" : "")
        : "настройки AFMF 2.1: недоступны";
}
