using System.Globalization;
using AllyFlow.Core.Contracts;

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
        "Нет прав на захват кадров: PresentMon нужен запуск Ally Flow от имени администратора или членство " +
        "в группе «Пользователи журналов производительности» (Performance Log Users). Добавить себя: " +
        "net localgroup \"Performance Log Users\" %USERNAME% /add, затем выйти из системы и войти снова.";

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
