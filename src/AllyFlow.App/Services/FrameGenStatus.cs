using AllyFlow.Core.Contracts;

namespace AllyFlow.App.Services;

public sealed record FrameGenStatusInfo(FrameGenState State, string Title, string Detail, GpuInfo? Gpu);

/// <summary>One reading of the driver's global AFMF setting on the target GPU.</summary>
/// <param name="Enabled">Null when the value cannot be read (see <paramref name="Problem"/>).</param>
/// <param name="Problem">Russian reason why AFMF cannot be read or switched; null when it can.</param>
public sealed record AfmfReading(bool Available, bool Supported, bool? Enabled, GpuInfo? Gpu, string? Problem)
{
    public static AfmfReading NotRead { get; } = new(false, false, null, null, "Состояние AFMF ещё не прочитано.");

    /// <summary>The value is known, so the switch can be used.</summary>
    public bool CanSwitch => Available && Supported && Enabled is not null;
}

/// <summary>Reads the driver and maps the reading plus per-game evidence to the four AFMF states (PLAN.md, stage 1).</summary>
public static class FrameGenStatus
{
    /// <summary>Reads the current driver value. Never throws.</summary>
    public static AfmfReading ReadDriver()
    {
        var f = AppServices.FluidMotion;
        try
        {
            if (!f.IsAvailable)
                return new(false, false, null, null, "AMD ADLX не подключён: " + (f.UnavailableReason ?? "причина неизвестна."));

            var gpu = f.SelectTargetGpu();
            if (gpu is null)
                return new(false, false, null, null, "Видеокарта AMD не найдена.");

            if (!f.IsAfmfSupported(gpu.Index))
                return new(true, false, null, gpu, $"{gpu.Name}, драйвер {gpu.DriverVersion}: драйвер сообщает, что AFMF не поддерживается.");

            var enabled = f.IsAfmfEnabled(gpu.Index);
            return enabled is null
                ? new(true, true, null, gpu, "Не удалось прочитать состояние AFMF из драйвера.")
                : new(true, true, enabled, gpu, null);
        }
        catch (Exception ex)
        {
            return new(false, false, null, null, "Ошибка чтения ADLX: " + ex.Message);
        }
    }

    /// <param name="framesSeenAt">When the frame check last found AMD AFMF frames while AFMF stayed on; null if never.</param>
    public static FrameGenStatusInfo Describe(AfmfReading reading, GameProfile? profile, DateTimeOffset? framesSeenAt)
    {
        if (!reading.CanSwitch)
            return Make(FrameGenState.Unavailable,
                (reading.Problem ?? "Нет данных от драйвера.") + " AFMF можно переключить вручную в AMD Software: Adrenalin.", reading.Gpu);

        var gpu = reading.Gpu!;
        if (reading.Enabled == false)
            return Make(FrameGenState.Off, $"{gpu.Name}: AFMF выключен в драйвере.", gpu);

        if (framesSeenAt is { } seen)
            return Make(FrameGenState.Working, $"Проверка кадров нашла кадры AMD AFMF в {seen.ToLocalTime():HH:mm:ss}.", gpu);

        if (profile?.AfmfManuallyConfirmedAt is { } at)
            return Make(FrameGenState.OnUnconfirmed,
                $"Ранее проверено вручную {at.ToLocalTime():dd.MM.yyyy HH:mm}. Текущая генерация не подтверждена.", gpu);

        return Make(FrameGenState.OnUnconfirmed,
            "Настройка включена. Нажмите «Проверить генерацию» во время игры или посмотрите статус в оверлее AMD.", gpu);
    }

    private static FrameGenStatusInfo Make(FrameGenState s, string detail, GpuInfo? gpu) =>
        new(s, Texts.FrameGen(s), detail, gpu);

    /// <summary>One journal line about the reading, e.g. at start-up.</summary>
    public static string JournalLine(AfmfReading r) => r.CanSwitch
        ? $"AFMF в драйвере {(r.Enabled == true ? "включён" : "выключен")} ({r.Gpu!.Name}, драйвер {r.Gpu.DriverVersion}, " +
          $"AMD Software {r.Gpu.AdrenalinVersion})."
        : "AFMF недоступен: " + (r.Problem ?? "нет данных от драйвера.");
}
