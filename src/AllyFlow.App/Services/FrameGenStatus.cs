using AllyFlow.Core.Contracts;

namespace AllyFlow.App.Services;

public sealed record FrameGenStatusInfo(FrameGenState State, string Title, string Detail, GpuInfo? Gpu);

/// <summary>Maps controller readings and per-game manual confirmation to the four AFMF states (PLAN.md, stage 1).</summary>
public static class FrameGenStatus
{
    public static FrameGenStatusInfo Read(GameProfile? profile)
    {
        var f = AppServices.FluidMotion;
        try
        {
            if (!f.IsAvailable)
                return Make(FrameGenState.Unavailable,
                    (f.UnavailableReason ?? "ADLX не инициализирован.") + " Используйте ручные шаги в AMD Software.", null);

            var gpu = f.SelectTargetGpu();
            if (gpu is null)
                return Make(FrameGenState.Unavailable, "Видеокарта AMD не найдена.", null);

            if (!f.IsAfmfSupported(gpu.Index))
                return Make(FrameGenState.Unavailable,
                    $"{gpu.Name}, драйвер {gpu.DriverVersion}: AFMF не поддерживается.", gpu);

            var enabled = f.IsAfmfEnabled(gpu.Index);
            if (enabled is null)
                return Make(FrameGenState.Unavailable, "Не удалось прочитать состояние AFMF.", gpu);

            if (enabled == false)
                return Make(FrameGenState.Off, $"{gpu.Name}: AFMF выключен в драйвере.", gpu);

            if (profile?.AfmfManuallyConfirmedAt is { } at)
                return Make(FrameGenState.OnUnconfirmed,
                    $"Ранее проверено вручную {at.ToLocalTime():dd.MM.yyyy HH:mm}. Текущая генерация не подтверждена.", gpu);

            return Make(FrameGenState.OnUnconfirmed,
                "Настройка включена, но нет данных о том, что кадры генерируются. " +
                "Проверьте статус в оверлее AMD и отметьте результат вручную.", gpu);
        }
        catch (Exception ex)
        {
            return Make(FrameGenState.Unavailable, "Ошибка чтения ADLX: " + ex.Message, null);
        }
    }

    private static FrameGenStatusInfo Make(FrameGenState s, string detail, GpuInfo? gpu) =>
        new(s, Texts.FrameGen(s), detail, gpu);
}
