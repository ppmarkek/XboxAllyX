using AllyFlow.Core.Contracts;

namespace AllyFlow.Metrics.Stats;

public static class MotionAdvice
{
    // Trial thresholds for a 120 Hz handheld. Never infer ghosting from FPS.
    public static string For(GenerationMode mode, double? fps, double? median, double? p99,
        int? ghosting, int? responsiveness)
    {
        if (ghosting >= 2)
            return mode == GenerationMode.None
                ? "Шлейфы есть и без генерации. Отключите размытие в движении, затем отдельно сравните TAA и FSR с исходным разрешением."
                : "Заметны шлейфы. Повторите поворот камеры без генерации при тех же настройках. Проверьте, что AFMF и генерация игры не включены вместе.";
        if (responsiveness <= 1 && mode != GenerationMode.None)
            return "Для лучшего отклика сравните с режимом без генерации. Снизьте тяжёлые эффекты и проверьте исходный FPS.";
        if (median is > 0 && p99 > median * 2)
            return "Редкие кадры занимают более двух обычных. Повторите маршрут после прогрева и попробуйте стабильный лимит FPS в игре.";
        if (fps is > 0 and < 50)
            return "Попробуйте приблизиться к 50–60 исходным кадрам/с. Сначала снизьте тени, затем отдельно проверьте FSR Quality и чёткость в движении.";
        if (mode == GenerationMode.Afmf && fps > 60)
            return "Для экрана 120 Гц сравните AFMF с лимитом 60 FPS в игре и режим без генерации с открытым FPS. Оцените отклик.";
        return "Сравните контур персонажа и прицел при резком развороте. При одинаковой чёткости выбирайте лучший отклик.";
    }
}
