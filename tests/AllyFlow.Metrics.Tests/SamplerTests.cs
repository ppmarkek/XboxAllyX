using AllyFlow.Core.Contracts;
using AllyFlow.Metrics.Frames;
using AllyFlow.Metrics.PresentMon;
using AllyFlow.Metrics.Sensors;

namespace AllyFlow.Metrics.Tests;

internal sealed class FakeCapture(string csv, TimeSpan? delay = null) : IFrameCaptureSource
{
    public int Calls { get; private set; }

    public async Task<FrameCapture> CaptureAsync(int processId, TimeSpan duration, CancellationToken ct = default)
    {
        Calls++;
        await Task.Delay(delay ?? TimeSpan.FromMilliseconds(120), ct);
        return PresentMonCsvParser.Parse(csv);
    }
}

internal sealed class CountingGpu(GpuSensorReading reading) : IGpuSensorProvider
{
    public int Reads;
    public bool IsAvailable => true;
    public GpuSensorReading? Read() { Interlocked.Increment(ref Reads); return reading; }
}

internal sealed class FakePower(double? watts) : ISystemPowerProvider
{
    public bool IsAvailable => true;
    public SystemPowerReading? Read() => new(PowerSource.Battery, watts);
}

public class SamplerTests
{
    private static readonly SamplerOptions FastPoll = new() { SensorPollInterval = TimeSpan.FromMilliseconds(10) };

    [Fact]
    public async Task Summary_combines_frames_and_sensors_with_sources()
    {
        var gpu = new CountingGpu(new GpuSensorReading(80, 70, 15));
        var sampler = new FrameMetricsSampler(new FakeCapture(SampleCsv.V1), gpu, new FakePower(22.5), FastPoll);

        var s = await sampler.MeasureAsync(1234, TimeSpan.FromSeconds(1), GenerationMode.None, PowerSource.Battery);

        Assert.Equal("game.exe", s.ProcessName);
        Assert.Equal(1234, s.ProcessId);
        Assert.Equal(TimeSpan.FromSeconds(1), s.Duration);
        Assert.Equal(new MetricValue<double>(50.0, MetricSource.PresentMon), s.SourceFps);
        Assert.Equal(new MetricValue<double>(80.0, MetricSource.Adlx), s.GpuUsagePercent);
        Assert.Equal(new MetricValue<double>(70.0, MetricSource.Adlx), s.GpuTemperatureC);
        Assert.Equal(new MetricValue<double>(15.0, MetricSource.Adlx), s.ChipPowerW);
        Assert.Equal(new MetricValue<double>(22.5, MetricSource.Windows), s.SystemPowerW);
        Assert.True(gpu.Reads > 0);
    }

    [Fact]
    public async Task Null_sensors_give_missing_values()
    {
        var sampler = new FrameMetricsSampler(new FakeCapture(SampleCsv.V3NoDisplay));
        var r = await sampler.MeasureDetailedAsync(1234, TimeSpan.FromSeconds(1), GenerationMode.None, PowerSource.Battery);

        Assert.Equal(MetricValue<double>.Missing, r.Summary.GpuUsagePercent);
        Assert.Equal(MetricValue<double>.Missing, r.Summary.GpuTemperatureC);
        Assert.Equal(MetricValue<double>.Missing, r.Summary.ChipPowerW);
        Assert.Equal(MetricValue<double>.Missing, r.Summary.SystemPowerW);
        Assert.Equal(MetricValue<double>.Missing, r.Summary.DisplayedFps);
        Assert.NotNull(r.Summary.SourceFps.Value);
    }

    [Fact]
    public async Task Summary_notes_explain_each_missing_value()
    {
        var sampler = new FrameMetricsSampler(new FakeCapture(SampleCsv.V3NoDisplay));
        var s = await sampler.MeasureAsync(1234, TimeSpan.FromSeconds(1), GenerationMode.None, PowerSource.AC);

        Assert.Contains(s.Notes, n => n.Contains("отображаемый FPS")); // DisplayedFps missing
        Assert.Contains(s.Notes, n => n.Contains("Датчики GPU недоступны")); // GPU sensors missing
        Assert.Contains(s.Notes, n => n.Contains("Питание от сети")); // SystemPowerW missing on AC
    }

    [Fact]
    public async Task System_power_is_missing_on_ac()
    {
        var sampler = new FrameMetricsSampler(new FakeCapture(SampleCsv.V1), null, new FakePower(30), FastPoll);
        var s = await sampler.MeasureAsync(1234, TimeSpan.FromSeconds(1), GenerationMode.None, PowerSource.AC);
        Assert.Equal(MetricValue<double>.Missing, s.SystemPowerW);
    }

    [Fact]
    public async Task Launcher_pid_is_flagged_in_notes()
    {
        var sampler = new FrameMetricsSampler(new FakeCapture(SampleCsv.V1));
        var r = await sampler.MeasureDetailedAsync(99, TimeSpan.FromSeconds(1), GenerationMode.None, PowerSource.AC);
        Assert.Equal("steam.exe", r.Summary.ProcessName);
        Assert.Contains(r.Notes, n => n.Contains("лаунчер"));
        Assert.Equal(r.Notes, r.Summary.Notes);
    }

    [Fact]
    public async Task Cancellation_propagates()
    {
        var sampler = new FrameMetricsSampler(new FakeCapture(SampleCsv.V1, TimeSpan.FromSeconds(30)),
            new CountingGpu(new(1, 1, 1)), null, FastPoll);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            sampler.MeasureAsync(1234, TimeSpan.FromSeconds(30), GenerationMode.None, PowerSource.AC, cts.Token));
    }

    [Fact]
    public async Task Overhead_check_polls_sensors_only_in_with_runs()
    {
        var gpu = new CountingGpu(new GpuSensorReading(50, 60, 10));
        var capture = new FakeCapture(SampleCsv.V1);
        var sampler = new FrameMetricsSampler(capture, gpu, null, FastPoll);

        var report = await OverheadCheck.RunAsync(sampler, 1234, TimeSpan.FromSeconds(1), GenerationMode.None,
            PowerSource.AC, pairs: 2);

        Assert.Equal(4, capture.Calls);
        Assert.Equal(2, report.WithSensors.Count);
        Assert.Equal(2, report.WithoutSensors.Count);
        Assert.All(report.WithSensors, r => { Assert.True(r.SensorsPolled); Assert.True(r.Sensors.GpuSampleCount > 0); });
        Assert.All(report.WithoutSensors, r => { Assert.False(r.SensorsPolled); Assert.Equal(0, r.Sensors.GpuSampleCount); });
        Assert.Equal(0.0, report.SourceFpsDeltaPercent!.Value, 9);
        Assert.Equal(0.0, report.P99DeltaMs!.Value, 9);
    }
}

public class ExportTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "AllyFlowTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public async Task Json_and_csv_round_trip()
    {
        var exporter = new RunExporter(_dir);
        var sampler = new FrameMetricsSampler(new FakeCapture(SampleCsv.V2WithAfmf),
            new CountingGpu(new GpuSensorReading(75.5, null, 12.25)), new FakePower(18),
            new SamplerOptions { SensorPollInterval = TimeSpan.FromMilliseconds(10), Exporter = exporter });

        var run = await sampler.MeasureDetailedAsync(1234, TimeSpan.FromSeconds(60), GenerationMode.Afmf, PowerSource.Battery);
        var files = sampler.LastExport!;

        Assert.StartsWith(_dir, files.JsonPath);
        Assert.True(File.Exists(files.JsonPath));
        Assert.True(File.Exists(files.SummaryCsvPath));
        Assert.True(File.Exists(files.FramesCsvPath));

        var doc = RunExporter.LoadJson(files.JsonPath);
        Assert.Equal(run.Summary with { Notes = [] }, doc.Summary with { Notes = [] }); // lists compare by reference
        Assert.Equal(run.Summary.Notes, doc.Summary.Notes);
        Assert.NotEmpty(doc.Summary.Notes);
        Assert.Equal(MetricValue<double>.Missing, doc.Summary.GpuTemperatureC);
        Assert.Equal(MetricSource.Windows, doc.Summary.SystemPowerW.Source);
        Assert.Equal(PresentMonCsvFormat.V2, doc.CsvFormat);
        Assert.Equal(run.Frames, doc.Frames);
        Assert.Equal(2, doc.GeneratedFrameCount);

        var frames = RunExporter.ReadFramesCsv(files.FramesCsvPath);
        Assert.Equal(run.Frames, frames);

        var sumLines = File.ReadAllLines(files.SummaryCsvPath);
        Assert.Equal(2, sumLines.Length);
        Assert.Contains("DisplayedFpsSource", sumLines[0]);
        Assert.Contains("SystemPowerWSource", sumLines[0]);
        Assert.Contains(",Windows", sumLines[1]);
    }

    [Fact]
    public void Default_directory_is_under_local_app_data()
    {
        Assert.EndsWith(Path.Combine("AllyFlow", "runs"), new RunExporter().Directory);
    }
}

public class PresentMonRunnerTests
{
    [Fact]
    public void Windows_battery_provider_reads_without_throwing()
    {
        var p = SystemPowerProviders.CreateDefault();
        var r = p.Read(); // desktop without battery: IsAvailable false, DischargeW null
        if (!p.IsAvailable) Assert.True(r is null || r.DischargeW is null);
        if (r?.DischargeW is { } w) Assert.InRange(w, 0, 500);
    }

    [Fact]
    public void Arguments_use_documented_2_6_1_flags()
    {
        var runner = new PresentMonRunner(new PresentMonOptions { ExecutablePath = "x.exe" });
        var args = runner.BuildArguments(4321, TimeSpan.FromSeconds(59.2), @"C:\t\out.csv", "AllyFlow-abc");

        Assert.Equal(
            ["--process_id", "4321", "--output_file", @"C:\t\out.csv", "--timed", "60", "--terminate_after_timed",
             "--stop_existing_session", "--session_name", "AllyFlow-abc", "--no_console_stats", "--track_frame_type"],
            args);
    }

    [Fact]
    public void Access_denied_stderr_maps_to_clear_error()
    {
        var r = new PresentMonRunner.ProcessResult(6, "",
            "error: failed to start trace session: access denied.\n       PresentMon requires either administrative privileges or to be run by a user in the\n       \"Performance Log Users\" user group.", false);
        var e = Assert.Throws<PresentMonException>(() => PresentMonRunner.ThrowOnFailure(r));
        Assert.Equal(PresentMonErrorKind.AccessDenied, e.Kind);
        Assert.Contains("Performance Log Users", e.Message);
    }

    [Fact]
    public void Existing_session_maps_to_session_error()
    {
        var r = new PresentMonRunner.ProcessResult(6, "", "error: a trace session named \"X\" is already running.", false);
        Assert.Equal(PresentMonErrorKind.SessionAlreadyRunning,
            Assert.Throws<PresentMonException>(() => PresentMonRunner.ThrowOnFailure(r)).Kind);
    }

    [Fact]
    public async Task Missing_executable_is_reported()
    {
        var runner = new PresentMonRunner(new PresentMonOptions { ExecutablePath = @"Z:\nope\PresentMon.exe", SkipRightsCheck = true });
        var e = await Assert.ThrowsAsync<PresentMonException>(() => runner.CaptureAsync(1, TimeSpan.FromSeconds(1)));
        Assert.Equal(PresentMonErrorKind.ExecutableNotFound, e.Kind);
    }

    /// <summary>Runs only `--help` (no ETW session). Skips silently when the exe was not fetched.</summary>
    [Fact]
    public async Task Pinned_exe_reports_pinned_version_when_present()
    {
        var runner = new PresentMonRunner();
        if (runner.ResolveExecutable() is null) return;
        Assert.Equal(PresentMonOptions.PinnedVersion, await runner.GetVersionAsync());
    }
}
