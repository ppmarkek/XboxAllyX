using AllyFlow.Core.Contracts;

namespace AllyFlow.Metrics.Sensors;

/// <summary>Averages of sensor samples taken during one interval. Missing when no sample had the value.</summary>
public sealed record SensorSummary(
    int GpuSampleCount,
    int PowerSampleCount,
    MetricValue<double> GpuUsagePercent,
    MetricValue<double> GpuTemperatureC,
    MetricValue<double> ChipPowerW,
    MetricValue<double> SystemPowerW)
{
    public static SensorSummary Empty { get; } = new(0, 0,
        MetricValue<double>.Missing, MetricValue<double>.Missing, MetricValue<double>.Missing, MetricValue<double>.Missing);
}

/// <summary>Polls GPU sensors and battery discharge on a fixed period until cancelled.</summary>
public sealed class SensorPoller(IGpuSensorProvider gpu, ISystemPowerProvider power, TimeSpan period)
{
    /// <summary>Runs until <paramref name="ct"/> is cancelled, then returns averages. Never throws on cancel.</summary>
    public async Task<SensorSummary> RunAsync(CancellationToken ct)
    {
        var usage = new List<double>();
        var temp = new List<double>();
        var chip = new List<double>();
        var sys = new List<double>();
        int gpuSamples = 0, powerSamples = 0;

        using var timer = new PeriodicTimer(period);
        try
        {
            do
            {
                if (gpu.IsAvailable && SafeRead(gpu.Read) is { } g)
                {
                    gpuSamples++;
                    if (g.UsagePercent is { } u) usage.Add(u);
                    if (g.TemperatureC is { } t) temp.Add(t);
                    if (g.ChipPowerW is { } c) chip.Add(c);
                }
                if (power.IsAvailable && SafeRead(power.Read) is { } p)
                {
                    powerSamples++;
                    if (p.DischargeW is { } w) sys.Add(w);
                }
            } while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false));
        }
        catch (OperationCanceledException) { }

        return new SensorSummary(gpuSamples, powerSamples,
            Avg(usage, gpu.Source), Avg(temp, gpu.Source), Avg(chip, gpu.Source),
            Avg(sys, MetricSource.Windows));
    }

    private static T? SafeRead<T>(Func<T?> read) where T : class
    {
        try { return read(); }
        catch { return null; } // a flaky sensor must not abort the frame capture
    }

    private static MetricValue<double> Avg(List<double> v, MetricSource s) =>
        v.Count == 0 ? MetricValue<double>.Missing : new MetricValue<double>(v.Average(), s);
}
