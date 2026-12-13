using AllyFlow.Core.Contracts;

namespace AllyFlow.Metrics;

/// <summary>Result of comparing the same interval with sensor polling on and off (PLAN.md stage 2).</summary>
/// <param name="SourceFpsDeltaPercent">(with − without) / without × 100. Negative means polling costs FPS.</param>
/// <param name="P99DeltaMs">with − without. Positive means polling worsens the 99th percentile.</param>
public sealed record OverheadReport(
    IReadOnlyList<RunResult> WithSensors,
    IReadOnlyList<RunResult> WithoutSensors,
    double? MeanSourceFpsWith,
    double? MeanSourceFpsWithout,
    double? SourceFpsDeltaPercent,
    double? MeanP99MsWith,
    double? MeanP99MsWithout,
    double? P99DeltaMs);

public static class OverheadCheck
{
    /// <summary>
    /// Runs <paramref name="pairs"/> pairs of captures of equal length, alternating the order
    /// (off/on, on/off, ...) so slow drift (heat, battery) does not bias one side.
    /// PresentMon itself runs in both cases; only GPU/battery polling is toggled.
    /// </summary>
    public static async Task<OverheadReport> RunAsync(FrameMetricsSampler sampler, int processId, TimeSpan duration,
        GenerationMode mode, PowerSource power, int pairs = 3, TimeSpan? pauseBetweenRuns = null, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pairs, 1);
        var with = new List<RunResult>();
        var without = new List<RunResult>();
        for (int i = 0; i < pairs; i++)
        {
            bool sensorsFirst = i % 2 == 1;
            foreach (var poll in sensorsFirst ? new[] { true, false } : [false, true])
            {
                var r = await sampler.MeasureDetailedAsync(processId, duration, mode, power, poll, ct).ConfigureAwait(false);
                (poll ? with : without).Add(r);
                if (pauseBetweenRuns is { } pause && pause > TimeSpan.Zero) await Task.Delay(pause, ct).ConfigureAwait(false);
            }
        }
        return Compare(with, without);
    }

    public static OverheadReport Compare(IReadOnlyList<RunResult> with, IReadOnlyList<RunResult> without)
    {
        double? fpsW = Mean(with.Select(r => r.Summary.SourceFps.Value));
        double? fpsO = Mean(without.Select(r => r.Summary.SourceFps.Value));
        double? p99W = Mean(with.Select(r => r.Summary.FrameTimeP99Ms.Value));
        double? p99O = Mean(without.Select(r => r.Summary.FrameTimeP99Ms.Value));
        return new OverheadReport(with, without, fpsW, fpsO,
            fpsW is { } a && fpsO is { } b && b > 0 ? (a - b) / b * 100.0 : null,
            p99W, p99O, p99W is { } c && p99O is { } d ? c - d : null);
    }

    private static double? Mean(IEnumerable<double?> values)
    {
        var v = values.Where(x => x.HasValue).Select(x => x!.Value).ToList();
        return v.Count == 0 ? null : v.Average();
    }
}
