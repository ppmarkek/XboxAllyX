using AllyFlow.Core.Contracts;
using AllyFlow.Metrics.Frames;

namespace AllyFlow.Metrics.Stats;

/// <summary>Frame statistics for one process over one interval, plus why a value is missing.</summary>
public sealed record FrameStats(
    int SourceFrameCount,
    int GeneratedFrameCount,
    int DisplayedFrameCount,
    MetricValue<double> SourceFps,
    MetricValue<double> FrameTimeMedianMs,
    MetricValue<double> FrameTimeP99Ms,
    MetricValue<double> DisplayedFps,
    IReadOnlyList<string> Notes)
{
    /// <summary>True when PresentMon reported at least one driver/SDK generated frame (FrameType column).</summary>
    public bool GeneratedFramesVisible => GeneratedFrameCount > 0;
}

public static class FrameStatistics
{
    /// <summary>
    /// Percentile with linear interpolation between closest ranks (same as Excel PERCENTILE.INC / numpy default).
    /// <paramref name="p"/> is 0..100.
    /// </summary>
    public static double Percentile(IReadOnlyList<double> sortedAscending, double p)
    {
        if (sortedAscending.Count == 0) throw new ArgumentException("No values.", nameof(sortedAscending));
        if (p is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(p));
        double rank = p / 100.0 * (sortedAscending.Count - 1);
        int lo = (int)Math.Floor(rank);
        int hi = (int)Math.Ceiling(rank);
        return sortedAscending[lo] + (sortedAscending[hi] - sortedAscending[lo]) * (rank - lo);
    }

    /// <summary>
    /// Computes stats for already-filtered frames of one process.
    /// Source FPS = 1000 * N / sum(frame time) over application frames.
    /// Displayed FPS comes only from PresentMon display-change data and is never derived from source FPS.
    /// </summary>
    public static FrameStats Compute(
        IReadOnlyList<FrameRecord> frames, bool hasDisplayColumn, bool hasFrameTypeColumn, GenerationMode mode)
    {
        var notes = new List<string>();
        var appTimes = new List<double>(frames.Count);
        int generated = 0, displayed = 0, afmf = 0;
        double appMs = 0, displayMs = 0;
        foreach (var frame in frames)
        {
            if (frame.IsGenerated)
            {
                generated++;
                if (string.Equals(frame.FrameType?.Trim(), "AMD AFMF", StringComparison.OrdinalIgnoreCase)) afmf++;
            }
            else if (frame.FrameTimeMs is double ms && ms > 0 && double.IsFinite(ms))
            {
                appTimes.Add(ms);
                appMs += ms;
            }
            if (frame.Displayed == true && frame.DisplayMs is double dt && dt > 0 && double.IsFinite(dt))
            {
                displayed++;
                displayMs += dt;
            }
        }

        var median = MetricValue<double>.Missing;
        var p99 = MetricValue<double>.Missing;
        var sourceFps = MetricValue<double>.Missing;

        if (appTimes.Count == 0)
        {
            notes.Add("PresentMon не записал ни одного кадра выбранного процесса: исходный FPS и время кадра не измерены.");
        }
        else
        {
            appTimes.Sort();
            median = new(Percentile(appTimes, 50), MetricSource.PresentMon);
            p99 = new(Percentile(appTimes, 99), MetricSource.PresentMon);

            if (mode == GenerationMode.InGame && generated == 0)
            {
                // In-game FG presents generated frames through the same swap chain; without FrameType
                // they cannot be told apart, so the present rate is not the source rate.
                notes.Add("Генерация в игре: PresentMon не отметил сгенерированные кадры (FrameType), поэтому их нельзя " +
                          "отделить от исходных. Исходный FPS не указан; время кадра описывает темп вывода всех кадров.");
            }
            else
            {
                sourceFps = new(1000.0 * appTimes.Count / appMs, MetricSource.PresentMon);
            }
        }

        if (afmf > 0)
            notes.Insert(0, $"PresentMon зафиксировал кадры AMD AFMF во время замера: {afmf}.");
        else if (mode == GenerationMode.Afmf)
            notes.Insert(0, "Генерация AFMF не подтверждена этим замером. Проверьте оверлей AMD в игре.");
        var displayedFps = MetricValue<double>.Missing;
        if (!hasDisplayColumn)
        {
            notes.Add("В данных PresentMon нет столбцов вывода на экран (MsBetweenDisplayChange/DisplayedTime/Dropped): отображаемый FPS не измерен.");
        }
        else if (mode == GenerationMode.Afmf && afmf == 0)
        {
            notes.Add(hasFrameTypeColumn
                ? "Режим AFMF, но PresentMon не увидел кадров «AMD AFMF»: кадры драйвера не видны, отображаемый FPS не измерен."
                : "Режим AFMF без столбца FrameType: PresentMon не видит кадры драйвера, отображаемый FPS не измерен.");
        }
        else if (displayed == 0)
        {
            notes.Add("PresentMon не сообщил о выведенных на экран кадрах: отображаемый FPS не измерен.");
        }
        else
        {
            displayedFps = new(1000.0 * displayed / displayMs, MetricSource.PresentMon);
        }

        return new FrameStats(appTimes.Count, generated, displayed, sourceFps, median, p99, displayedFps, notes);
    }

    public static FrameStats Compute(FrameCapture capture, IReadOnlyList<FrameRecord> filtered, GenerationMode mode) =>
        Compute(filtered, capture.HasDisplayColumn, capture.HasFrameTypeColumn, mode);
}
