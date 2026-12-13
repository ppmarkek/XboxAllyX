using System.Buffers.Binary;
using AllyFlow.Metrics.Frames;

namespace AllyFlow.Metrics.Tests;

/// <summary>
/// Driver frame-type reports (Intel-PresentMon ETW provider). Payload layouts follow PresentMon v2.6.1
/// PresentData/ETW/Intel_PresentMon.h, packed to 1 byte.
/// </summary>
public class DriverFrameReportTests
{
    private static readonly Guid Other = new("802EC45A-1E99-4B83-9920-87C98277BA9D"); // Microsoft-Windows-DxgKrnl

    /// <summary>FlipFrameType_Info (v0) or FlipFrameType_Info_2 (v1).</summary>
    private static byte[] Flip(byte type, byte version = 1)
    {
        var b = new byte[version == 0 ? 17 : 25];
        BinaryPrimitives.WriteUInt32LittleEndian(b, 0);           // VidPnSourceId
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), 0); // LayerIndex
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(8), 77);// PresentId
        b[16] = type;
        if (version == 1) BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(17), 123456789);
        return b;
    }

    /// <summary>PresentFrameType_Info (v0) or PresentFrameType_Info_2 (v1).</summary>
    private static byte[] Present(byte type, byte version = 0)
    {
        var b = new byte[version == 0 ? 5 : 9];
        BinaryPrimitives.WriteUInt32LittleEndian(b, 42); // FrameId
        b[4] = type;
        return b;
    }

    [Theory]
    [InlineData(FrameTypeEvents.FlipFrameTypeId, 0)]
    [InlineData(FrameTypeEvents.FlipFrameTypeId, 1)]
    public void Reads_the_frame_type_of_flip_reports(ushort id, byte version)
    {
        Assert.True(FrameTypeEvents.TryGetFrameType(id, version, Flip(FrameTypeEvents.AmdAfmf, version), out var t));
        Assert.Equal(FrameTypeEvents.AmdAfmf, t);
    }

    [Theory]
    [InlineData(FrameTypeEvents.PresentFrameTypeId, 0)]
    [InlineData(FrameTypeEvents.PresentFrameTypeId, 1)]
    public void Reads_the_frame_type_of_present_reports(ushort id, byte version)
    {
        Assert.True(FrameTypeEvents.TryGetFrameType(id, version, Present(FrameTypeEvents.Repeated, version), out var t));
        Assert.Equal(FrameTypeEvents.Repeated, t);
    }

    [Fact]
    public void Rejects_short_payloads_unknown_versions_and_other_events()
    {
        Assert.False(FrameTypeEvents.TryGetFrameType(FrameTypeEvents.FlipFrameTypeId, 1, Flip(1, 0), out _)); // 17 < 25
        Assert.False(FrameTypeEvents.TryGetFrameType(FrameTypeEvents.FlipFrameTypeId, 2, Flip(1), out _));
        Assert.False(FrameTypeEvents.TryGetFrameType(0x0034, 0, new byte[8], out _)); // AppSimulationStart
        Assert.False(FrameTypeEvents.TryGetFrameType(FrameTypeEvents.PresentFrameTypeId, 0, new byte[4], out _));
    }

    [Fact]
    public void Counter_sorts_reports_by_type_and_ignores_other_providers()
    {
        var c = new DriverFrameCounter(gameProcessId: 1234);
        c.Add(Other, 1, 0, 4, Flip(FrameTypeEvents.AmdAfmf)); // same id, other provider
        c.Add(FrameTypeEvents.ProviderId, 2, 1, 4, Flip(FrameTypeEvents.AmdAfmf));
        c.Add(FrameTypeEvents.ProviderId, 2, 1, 4, Flip(FrameTypeEvents.Original));
        c.Add(FrameTypeEvents.ProviderId, 1, 0, 1234, Present(FrameTypeEvents.Repeated));
        c.Add(FrameTypeEvents.ProviderId, 1, 1, 1234, Present(FrameTypeEvents.IntelXefg, 1));
        c.Add(FrameTypeEvents.ProviderId, 0x0034, 0, 1234, new byte[4]); // app timing event, not a frame report

        Assert.Equal(new DriverFrameReport(6, 4, 1, 1, 1, 1, 2), c.ToReport());
    }

    // ---- Verdicts with driver reports (game renders 60 fps, PresentMon rows all «Application») ----

    private static FrameCapture AppOnly(int frames = 300) =>
        PresentMonCsvParser.Parse(SampleCsv.V3(Enumerable.Repeat(1000.0 / 60, frames)));

    [Fact]
    public void Driver_afmf_reports_confirm_generation_when_presentmon_rows_have_no_labels()
    {
        var probe = AfmfProbe.Analyze(AppOnly(), 1234, driver: new DriverFrameReport(601, 600, 300, 300, 0, 0, 0));

        Assert.Equal(AfmfVerdict.DriverReported, probe.Verdict);
        Assert.True(probe.Confirmed);
        Assert.Equal(300, probe.Driver!.Afmf);
    }

    [Fact]
    public void Driver_reports_without_generated_frames_mean_afmf_does_not_run()
    {
        var probe = AfmfProbe.Analyze(AppOnly(), 1234, driver: new DriverFrameReport(301, 300, 0, 300, 0, 0, 0));

        Assert.Equal(AfmfVerdict.DriverReportsNone, probe.Verdict);
        Assert.False(probe.Confirmed);
    }

    [Fact]
    public void Driver_repeated_reports_mean_afmf_runs_and_repeats_frames()
    {
        var probe = AfmfProbe.Analyze(AppOnly(), 1234, driver: new DriverFrameReport(401, 400, 0, 300, 100, 0, 0));
        Assert.Equal(AfmfVerdict.Inserted, probe.Verdict);
        Assert.True(probe.Confirmed);
    }

    [Fact]
    public void Silent_driver_decides_nothing()
    {
        // Only the trace header was recorded: the driver does not report frame types.
        var probe = AfmfProbe.Analyze(AppOnly(), 1234, driver: new DriverFrameReport(1, 0, 0, 0, 0, 0, 0));
        Assert.Equal(AfmfVerdict.Unknown, probe.Verdict);

        // A handful of reports is not enough to call it.
        Assert.Equal(AfmfVerdict.Unknown,
            AfmfProbe.Analyze(AppOnly(), 1234, driver: new DriverFrameReport(11, 10, 0, 10, 0, 0, 0)).Verdict);
    }

    [Fact]
    public void Counter_twice_the_game_rate_wins_over_reports_without_generated_frames()
    {
        var probe = AfmfProbe.Analyze(AppOnly(), 1234, [120, 120, 120], new DriverFrameReport(301, 300, 0, 300, 0, 0, 0));
        Assert.Equal(AfmfVerdict.CounterShowsMore, probe.Verdict);
    }

    [Fact]
    public void Driver_afmf_reports_count_even_without_game_rows()
    {
        var probe = AfmfProbe.Analyze(FrameCapture.Empty, 1234, driver: new DriverFrameReport(201, 200, 100, 100, 0, 0, 0));
        Assert.Equal(AfmfVerdict.DriverReported, probe.Verdict);
    }

    [Fact]
    public void Missing_etl_file_is_reported_not_thrown()
    {
        Assert.Null(EtlFrameTypeReader.Read(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".etl"), null, out var error));
        Assert.NotNull(error);
    }

    /// <summary>
    /// Opt-in: set ALLYFLOW_TEST_ETL to any .etl file (for example PresentMon's Tests/Gold/test_case_2.etl) to check
    /// that the ETW consumer plumbing reads events. Reading a file needs no administrator rights.
    /// </summary>
    [Fact]
    public void Reads_events_from_a_real_etl_file_when_enabled()
    {
        var path = Environment.GetEnvironmentVariable("ALLYFLOW_TEST_ETL");
        if (string.IsNullOrEmpty(path)) return;
        var report = EtlFrameTypeReader.Read(path, null, out var error);
        Assert.Null(error);
        Assert.NotNull(report);
        Assert.True(report!.TotalEvents > 1000, $"only {report.TotalEvents} events read");
    }
}
