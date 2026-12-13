using AllyFlow.Core.Contracts;
using AllyFlow.Metrics.Frames;
using AllyFlow.Metrics.PresentMon;
using AllyFlow.Metrics.Sensors;
using AllyFlow.Metrics.Stats;

namespace AllyFlow.Metrics;

/// <summary>Everything one measurement produced: the contract summary, the raw frames and diagnostic notes.</summary>
public sealed record RunResult(
    RunSummary Summary,
    PresentMonCsvFormat CsvFormat,
    bool SensorsPolled,
    FrameStats Stats,
    SensorSummary Sensors,
    IReadOnlyList<FrameRecord> Frames,
    IReadOnlyList<string> Notes);

public sealed class SamplerOptions
{
    /// <summary>When false, no GPU/battery polling happens during capture (used by the overhead check).</summary>
    public bool PollSensors { get; init; } = true;
    public TimeSpan SensorPollInterval { get; init; } = TimeSpan.FromSeconds(1);
    /// <summary>When set, every run is exported (CSV + JSON) to this exporter.</summary>
    public RunExporter? Exporter { get; init; }
    /// <summary>Names never treated as the game (applied to rows of the captured pid as a warning).</summary>
    public IReadOnlySet<string> LauncherNames { get; init; } = ProcessFilter.DefaultLauncherNames;
}

/// <summary>
/// <see cref="IFrameMetricsSampler"/> over PresentMon plus optional sensors.
/// DisplayedFps is never derived from SourceFps; see <see cref="FrameStatistics.Compute(IReadOnlyList{FrameRecord},bool,bool,GenerationMode)"/>.
/// </summary>
public sealed class FrameMetricsSampler(
    IFrameCaptureSource capture,
    IGpuSensorProvider? gpu = null,
    ISystemPowerProvider? power = null,
    SamplerOptions? options = null,
    TimeProvider? time = null) : IFrameMetricsSampler
{
    private readonly IGpuSensorProvider _gpu = gpu ?? NullGpuSensorProvider.Instance;
    private readonly ISystemPowerProvider _power = power ?? NullSystemPowerProvider.Instance;
    private readonly SamplerOptions _o = options ?? new SamplerOptions();
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Exported files of the last run, if an exporter is configured.</summary>
    public ExportedRun? LastExport { get; private set; }

    public async Task<RunSummary> MeasureAsync(int processId, TimeSpan duration, GenerationMode mode, PowerSource power,
        CancellationToken ct = default) =>
        (await MeasureDetailedAsync(processId, duration, mode, power, ct).ConfigureAwait(false)).Summary;

    public Task<RunResult> MeasureDetailedAsync(int processId, TimeSpan duration, GenerationMode mode, PowerSource power,
        CancellationToken ct = default) =>
        MeasureDetailedAsync(processId, duration, mode, power, _o.PollSensors, ct);

    public async Task<RunResult> MeasureDetailedAsync(int processId, TimeSpan duration, GenerationMode mode,
        PowerSource power, bool pollSensors, CancellationToken ct = default)
    {
        var startedAt = _time.GetLocalNow();
        var notes = new List<string>();

        using var sensorCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task<SensorSummary> sensorTask = pollSensors && (_gpu.IsAvailable || _power.IsAvailable)
            ? Task.Run(() => new SensorPoller(_gpu, _power, _o.SensorPollInterval).RunAsync(sensorCts.Token), CancellationToken.None)
            : Task.FromResult(SensorSummary.Empty);

        FrameCapture cap;
        try
        {
            cap = await capture.CaptureAsync(processId, duration, ct).ConfigureAwait(false);
        }
        finally
        {
            sensorCts.Cancel();
        }
        var sensors = await sensorTask.ConfigureAwait(false);

        var filter = new ProcessFilter { ProcessId = processId, ExcludedNames = _o.LauncherNames };
        var frames = filter.Apply(cap.Frames);
        var processName = frames.FirstOrDefault()?.ProcessName ?? "";
        if (processName.Length > 0 && filter.IsLauncher(processName))
            notes.Add($"Процесс {processId} — «{processName}», это лаунчер или оверлей, а не игра.");

        var stats = FrameStatistics.Compute(cap, frames, mode);
        notes.AddRange(stats.Notes);

        if (!pollSensors)
        {
            notes.Add("Датчики не опрашивались во время замера: загрузка, температура и мощность не измерены.");
        }
        else
        {
            if (!_gpu.IsAvailable)
                notes.Add("Датчики GPU недоступны (нет AMD ADLX): загрузка, температура и мощность чипа не измерены.");
            else
            {
                if (sensors.GpuUsagePercent.Value is null) notes.Add("Драйвер не сообщил загрузку GPU.");
                if (sensors.GpuTemperatureC.Value is null) notes.Add("Драйвер не сообщил температуру GPU.");
                if (sensors.ChipPowerW.Value is null) notes.Add("Драйвер не сообщил мощность чипа.");
            }
            if (power == PowerSource.Battery && sensors.SystemPowerW.Value is null)
                notes.Add("Скорость разряда батареи недоступна: мощность системы не измерена.");
        }
        if (power == PowerSource.AC)
            notes.Add("Питание от сети: мощность системы измеряется только по разряду батареи, поэтому не указана.");

        var summary = new RunSummary(
            ProcessName: processName,
            ProcessId: processId,
            StartedAt: startedAt,
            Duration: duration,
            Power: power,
            Mode: mode,
            SourceFps: stats.SourceFps,
            FrameTimeMedianMs: stats.FrameTimeMedianMs,
            FrameTimeP99Ms: stats.FrameTimeP99Ms,
            DisplayedFps: stats.DisplayedFps,
            GpuUsagePercent: sensors.GpuUsagePercent,
            GpuTemperatureC: sensors.GpuTemperatureC,
            ChipPowerW: sensors.ChipPowerW,
            SystemPowerW: power == PowerSource.Battery ? sensors.SystemPowerW : MetricValue<double>.Missing,
            Notes: notes.ToArray());

        var result = new RunResult(summary, cap.Format, pollSensors, stats, sensors, frames, notes);
        if (_o.Exporter is { } exporter) LastExport = exporter.Export(result);
        return result;
    }
}
