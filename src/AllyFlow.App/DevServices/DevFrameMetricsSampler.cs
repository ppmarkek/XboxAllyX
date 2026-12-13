using AllyFlow.Core.Contracts;

namespace AllyFlow.App.DevServices;

/// <summary>
/// Fake sampler: waits at most 5 s regardless of the requested duration and returns plausible numbers.
/// Some metrics are deliberately missing so the UI's "—" path is exercised.
/// </summary>
public sealed class DevFrameMetricsSampler : IFrameMetricsSampler
{
    private static readonly TimeSpan MaxDevWait = TimeSpan.FromSeconds(5);

    public async Task<RunSummary> MeasureAsync(int processId, TimeSpan duration, GenerationMode mode, PowerSource power,
        CancellationToken ct = default)
    {
        var started = DateTimeOffset.Now;
        await Task.Delay(duration < MaxDevWait ? duration : MaxDevWait, ct).ConfigureAwait(false);

        var rnd = Random.Shared;
        double fps = mode == GenerationMode.None ? 55 + rnd.NextDouble() * 5 : 50 + rnd.NextDouble() * 5;
        double median = 1000.0 / fps;
        string name;
        try { using var p = System.Diagnostics.Process.GetProcessById(processId); name = p.ProcessName; }
        catch { name = "unknown"; }

        return new RunSummary(
            name, processId, started, duration, power, mode,
            SourceFps: new(fps, MetricSource.PresentMon),
            FrameTimeMedianMs: new(median, MetricSource.PresentMon),
            FrameTimeP99Ms: new(median * (1.3 + rnd.NextDouble() * 0.4), MetricSource.PresentMon),
            DisplayedFps: MetricValue<double>.Missing,
            GpuUsagePercent: new(70 + rnd.NextDouble() * 25, MetricSource.Windows),
            GpuTemperatureC: MetricValue<double>.Missing,
            ChipPowerW: new(power == PowerSource.Battery ? 15 + rnd.NextDouble() * 3 : 25 + rnd.NextDouble() * 5, MetricSource.Adlx),
            SystemPowerW: MetricValue<double>.Missing,
            Notes:
            [
                "Заглушка: отображаемый FPS не измеряется (нет надёжного счётчика кадров драйвера).",
                "Заглушка: температура GPU и мощность системы не измеряются.",
            ]);
    }
}
