using System.Globalization;
using AllyFlow.Core.Contracts;
using AllyFlow.Core.Sessions;

namespace AllyFlow.App.Services;

/// <summary>Russian UI wording for contract values.</summary>
public static class Texts
{
    public static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");
    public const string Missing = "—";

    public static string Mode(GenerationMode m) => m switch
    {
        GenerationMode.None => "Без генерации",
        GenerationMode.Afmf => "AFMF (драйвер AMD)",
        GenerationMode.InGame => "Генерация в игре (FSR FG и др.)",
        _ => m.ToString(),
    };

    public static string Power(PowerSource p) => p == PowerSource.Battery ? "Батарея" : "Сеть";

    public static string Source(MetricSource s) => s switch
    {
        MetricSource.PresentMon => "PresentMon",
        MetricSource.Adlx => "AMD ADLX",
        MetricSource.Windows => "счётчики Windows",
        MetricSource.Manual => "вручную",
        _ => "нет источника",
    };

    public static bool Has(MetricValue<double>? v) => v?.Value is not null && v.Source != MetricSource.None;

    /// <summary>"59,8 к/с" or "—" when the value is missing.</summary>
    public static string Metric(MetricValue<double>? v, string unit, string format = "0.0") =>
        Has(v) ? $"{v!.Value!.Value.ToString(format, Ru)} {unit}".TrimEnd() : Missing;

    /// <summary>Source label for a metric; empty for missing values.</summary>
    public static string MetricSourceLabel(MetricValue<double>? v) =>
        Has(v) ? "источник: " + Source(v!.Source) : "нет надёжного счётчика";

    public static string FrameGen(FrameGenState s) => s switch
    {
        FrameGenState.Unavailable => "Недоступно",
        FrameGenState.Off => "Выключено",
        FrameGenState.OnUnconfirmed => "Включено, работа не подтверждена",
        FrameGenState.Working => "Работает (подтверждено)",
        _ => s.ToString(),
    };

    public static string Ghosting(int g) => g switch
    {
        0 => "0 — шлейфы не видны",
        1 => "1 — заметны только при замедлении",
        2 => "2 — видны во время игры",
        3 => "3 — мешают целиться или читать",
        _ => Missing,
    };

    public static string Responsiveness(int r) => r switch
    {
        0 => "0 — мешает играть",
        1 => "1 — заметная задержка",
        2 => "2 — приемлемо",
        3 => "3 — без замечаний",
        _ => Missing,
    };

    public static string Rating(QualityRating? r) => r is null
        ? "Оценки ещё нет"
        : $"Шлейфы: {Ghosting(r.Ghosting)}; отклик: {Responsiveness(r.Responsiveness)} ({r.RatedAt.ToLocalTime():dd.MM.yyyy HH:mm})";

    public static string ApplyResult(SessionApplyResult r) => r switch
    {
        SessionApplyResult.Applied => "настройка применена и проверена",
        SessionApplyResult.AlreadyInDesiredState => "настройка уже была в нужном состоянии",
        SessionApplyResult.Unavailable => "AFMF недоступен, настройки не изменены",
        SessionApplyResult.VerifyFailed => "после записи значение не совпало, проверьте AMD Software",
        SessionApplyResult.AnotherSessionActive => "уже идёт сессия другой игры",
        _ => r.ToString(),
    };

    public static string RestoreResult(SessionRestoreResult r) => r switch
    {
        SessionRestoreResult.Restored => "исходная настройка возвращена",
        SessionRestoreResult.SkippedUserChanged => "настройку изменили вручную, оставляем как есть",
        SessionRestoreResult.NothingToRestore => "восстанавливать нечего",
        SessionRestoreResult.Failed => "не удалось вернуть настройку, проверьте AMD Software",
        _ => r.ToString(),
    };

    public const string CaptureRightsMissing =
        "Нет прав на захват кадров: PresentMon нужны права администратора. Перезапустите Ally Flow с правами администратора " +
        "(кнопка «Перезапустить с правами администратора» или «Да» в запросе Windows при запуске). Чтобы обходиться без " +
        "запроса, один раз добавьте себя в группу «Пользователи журналов производительности»: в PowerShell от имени " +
        "администратора выполните Add-LocalGroupMember -SID S-1-5-32-559 -Member (whoami), затем выйдите из системы и войдите снова.";

    /// <summary>Russian outcome of the AFMF switch, for the line under it.</summary>
    /// <param name="problem">Why AFMF cannot be read, from the current <see cref="AfmfReading"/>.</param>
    public static string SwitchResult(AfmfSwitchResult r, DateTimeOffset at, string? problem)
    {
        string time = at.ToLocalTime().ToString("HH:mm:ss");
        string wanted = r.Requested ? "включён" : "выключен";
        return r.Outcome switch
        {
            AfmfSwitchOutcome.Changed when r.Requested =>
                $"✓ AFMF включён в {time}, драйвер подтвердил значение. Переключитесь в игру: AFMF работает в полноэкранном " +
                "или безрамочном режиме при выключенном VSync.",
            AfmfSwitchOutcome.Changed => $"✓ AFMF выключен в {time}, драйвер подтвердил значение.",
            AfmfSwitchOutcome.AlreadySet => $"AFMF уже {wanted} в драйвере (проверено в {time}).",
            AfmfSwitchOutcome.Unavailable =>
                (problem ?? "AMD ADLX недоступен.") + " Переключите AFMF в AMD Software: Adrenalin (Игры → Графика).",
            AfmfSwitchOutcome.NotSupported =>
                $"{r.Gpu?.Name ?? "Видеокарта"}: драйвер сообщает, что AFMF не поддерживается. Обновите драйвер AMD.",
            AfmfSwitchOutcome.ReadFailed =>
                "Не удалось прочитать состояние AFMF, поэтому настройка не изменена. Повторите или проверьте AMD Software.",
            AfmfSwitchOutcome.VerifyFailed =>
                $"Драйвер не подтвердил изменение: после записи AFMF {OnOff(r.After)}. Возможно, настройку держит " +
                "Armoury Crate SE или профиль игры в AMD Software.",
            AfmfSwitchOutcome.Busy => SessionActions.WriterBusyMessage,
            _ => r.Outcome.ToString(),
        };
    }

    /// <summary>Who changed AFMF last and when, e.g. «Включён в Ally Flow в 19:42:10 (кнопка «Включить AFMF»).».</summary>
    public static string Change(AfmfChange c)
    {
        string what = c.Enabled ? "Включён" : "Выключен";
        string time = c.At.ToLocalTime().ToString("HH:mm:ss");
        return c.Origin == AfmfChangeOrigin.App
            ? $"{what} в Ally Flow в {time} ({c.Trigger})."
            : $"{what} вне Ally Flow, замечено в {time}: его переключили AMD Software, Armoury Crate SE или другая программа.";
    }

    private static string OnOff(bool? v) => v switch { true => "включён", false => "выключен", null => "не читается" };

    /// <summary>Russian reason for a failed frame capture.</summary>
    public static string CaptureError(AllyFlow.Metrics.PresentMon.PresentMonException e) => e.Kind switch
    {
        AllyFlow.Metrics.PresentMon.PresentMonErrorKind.ExecutableNotFound =>
            "PresentMon не найден. Выполните build.ps1 или src\\AllyFlow.Metrics\\tools\\fetch-presentmon.ps1 и пересоберите приложение.",
        AllyFlow.Metrics.PresentMon.PresentMonErrorKind.AccessDenied => CaptureRightsMissing,
        AllyFlow.Metrics.PresentMon.PresentMonErrorKind.SessionAlreadyRunning =>
            "Сессия PresentMon с таким именем уже запущена. Закройте другие копии PresentMon и повторите.",
        AllyFlow.Metrics.PresentMon.PresentMonErrorKind.Timeout =>
            "PresentMon не завершился вовремя и был остановлен. Повторите замер.",
        _ => "PresentMon завершился с ошибкой: " + e.Message,
    };

    public static string KeyKind(string key)
    {
        if (key.StartsWith(GameKeys.ProcessPrefix, StringComparison.Ordinal)) return "только имя процесса";
        if (key.Contains('!') && !key.Contains('\\')) return "AUMID (Xbox / MSIX)";
        if (Path.IsPathRooted(key)) return "путь к exe";
        return "указано вручную";
    }
}

public static class GameKeys
{
    public const string ProcessPrefix = "process:";
}
